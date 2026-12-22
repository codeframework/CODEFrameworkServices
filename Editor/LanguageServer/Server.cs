using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace CODE.Framework.Services.Dsl.LanguageServer;

internal sealed class Server
{
    private readonly SemaphoreSlim _writer = new(1);
    private readonly Workspace _workspace = new();
    private readonly Dictionary<string, (Task Work, CancellationTokenSource Cancellation)> _requests = [];
    private CancellationTokenSource? _analysis;
    private Task _pending = Task.CompletedTask;
    private bool _initialized;
    private bool _shutdown;

    public async Task<int> RunAsync(Stream input, Stream output)
    {
        Console.Error.WriteLine("Contract language server started.");
        using var reader = new BufferedStream(input);
        while (await ReadAsync(reader) is { } message)
        {
            var method = message["method"]?.GetValue<string>();
            if (method == "exit") break;
            foreach (var pair in _requests.Where(p => p.Value.Work.IsCompleted).ToArray())
            {
                await pair.Value.Work;
                pair.Value.Cancellation.Dispose();
                _requests.Remove(pair.Key);
            }

            if (method == "$/cancelRequest" && message["params"]?["id"] is { } cancelId && _requests.TryGetValue(cancelId.ToJsonString(), out var request))
                request.Cancellation.Cancel();

            if (_initialized && !_shutdown && method != null && _workspace.Update(method, message["params"]) is { } change)
            {
                _analysis?.Cancel();
                _analysis?.Dispose();
                _analysis = new CancellationTokenSource();
                _pending = AnalyzeAsync(output, change, _pending, _analysis.Token);
                continue;
            }
            if (message["id"] is not { } id || method == null) continue;

            if (_shutdown || (!_initialized && method != "initialize"))
                await ErrorAsync(output, id, _shutdown ? -32600 : -32002, "Server is not running.");
            else if (method == "initialize" && !_initialized)
            {
                _initialized = true;
                _workspace.Configure(message["params"]);
                var capabilities = new
                {
                    textDocumentSync = 1,
                    completionProvider = new { triggerCharacters = new[] { "=", "." } },
                    hoverProvider = true,
                    definitionProvider = true,
                    codeActionProvider = true,
                    codeLensProvider = (bool?)message["params"]?["initializationOptions"]?["contractLenses"] == true ? new { resolveProvider = false } : null,
                    renameProvider = (bool?)message["params"]?["initializationOptions"]?["trusted"] == true,
                    referencesProvider = true,
                    documentSymbolProvider = true,
                    workspaceSymbolProvider = true,
                    foldingRangeProvider = true,
                    documentFormattingProvider = true,
                    documentRangeFormattingProvider = true,
                    documentOnTypeFormattingProvider = new { firstTriggerCharacter = ";", moreTriggerCharacter = new[] { "}" } }
                };
                await ReplyAsync(output, id, new { capabilities, serverInfo = new { name = "CODE Framework Contracts" } });
            }
            else if (method == "shutdown")
            {
                _shutdown = true;
                await StopRequestsAsync();
                _analysis?.Cancel();
                await _pending;
                await ReplyAsync(output, id, null);
            }
            else if (method is "workspace/symbol" or "workspace/contractDefinition" || method.StartsWith("textDocument/", StringComparison.Ordinal))
            {
                var key = id.ToJsonString();
                if (_requests.ContainsKey(key))
                {
                    await ErrorAsync(output, id, -32600, "Duplicate active request ID.");
                    continue;
                }

                var workspace = _workspace.Copy();
                var cancellation = new CancellationTokenSource();
                var task = Task.Run(() => RespondAsync(workspace, output, id, method, message, cancellation.Token));
                _requests.Add(key, (task, cancellation));
            }
            else
                await ErrorAsync(output, id, -32601, "Unknown method.");
        }

        await StopRequestsAsync();
        _analysis?.Cancel();
        await _pending;
        _analysis?.Dispose();
        return _shutdown ? 0 : 1;
    }

    private async Task StopRequestsAsync()
    {
        foreach (var request in _requests.Values) request.Cancellation.Cancel();
        await Task.WhenAll(_requests.Values.Select(r => r.Work));
        foreach (var request in _requests.Values) request.Cancellation.Dispose();
        _requests.Clear();
    }

    private async Task RespondAsync(Workspace workspace, Stream output, JsonNode id, string method, JsonNode message, CancellationToken token)
    {
        try
        {
            var parameters = message["params"]!;
            token.ThrowIfCancellationRequested();
            if (method == "workspace/contractDefinition")
            {
                await ReplyAsync(output, id, ProjectSources.Definition(workspace, parameters, token));
                return;
            }

            if (method == "workspace/symbol")
            {
                var symbols = workspace.Search((string?)parameters["query"] ?? "", token).Select(Navigation.Describe).ToArray();
                await ReplyAsync(output, id, symbols);
                return;
            }

            var language = new Language(workspace.Snapshot(), parameters, token);
            var navigation = new Navigation(language);
            object? result = method switch
            {
                "textDocument/completion" => language.Complete(token),
                "textDocument/hover" => language.Hover(token),
                "textDocument/definition" => navigation.Definition(token),
                "textDocument/documentSymbol" => navigation.Outline(),
                "textDocument/references" => navigation.References((bool?)parameters["context"]?["includeDeclaration"] == true, token),
                "textDocument/foldingRange" => navigation.Folding(),
                "textDocument/codeAction" => new Refactoring(language, navigation).Actions(parameters),
                "textDocument/contractPreview" => Preview.Render(language, (bool?)parameters["routes"] == true, token),
                "textDocument/codeLens" => Preview.Lenses(language, token),
                "textDocument/rename" => new Refactoring(language, navigation).Rename((string)parameters["newName"]!, token),
                "textDocument/formatting" or "textDocument/rangeFormatting" or "textDocument/onTypeFormatting" => Formatter.Format(language, parameters, token),
                _ => null
            };
            token.ThrowIfCancellationRequested();
            await ReplyAsync(output, id, result);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            await ErrorAsync(output, id, -32800, "Request cancelled.");
        }
        catch (Exception exception)
        {
            await ErrorAsync(output, id, -32602, $"Contract request failed ({exception.GetType().Name}).");
        }
    }

    private async Task AnalyzeAsync(Stream output, string? closed, Task previous, CancellationToken token)
    {
        var snapshot = _workspace.Snapshot();
        await previous;
        if (closed != "")
            await WriteAsync(output, new { jsonrpc = "2.0", method = "textDocument/publishDiagnostics", @params = new { uri = closed, diagnostics = Array.Empty<object>() } });
        try
        {
            await Task.Delay(80, token);
            var results = await Task.Run(() => Workspace.Analyze(snapshot, token), token);
            foreach (var report in results)
            {
                token.ThrowIfCancellationRequested();
                await WriteAsync(output, new { jsonrpc = "2.0", method = "textDocument/publishDiagnostics", @params = report });
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception exception)
        {
            Console.Error.WriteLine($"Analysis failed ({exception.GetType().Name}).");
        }
    }

    private static async Task<JsonNode?> ReadAsync(Stream input)
    {
        var header = new byte[8192];
        var length = 0;
        while (length < header.Length)
        {
            if (await input.ReadAsync(header.AsMemory(length, 1)) == 0)
            {
                if (length == 0) return null;
                throw new EndOfStreamException();
            }

            length++;
            if (length < 4 || !header.AsSpan(length - 4, 4).SequenceEqual("\r\n\r\n"u8)) continue;
            var fields = Encoding.ASCII.GetString(header, 0, length).Split("\r\n");
            var field = fields.FirstOrDefault(line => line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase));
            if (field == null || !int.TryParse(field[15..], out var size) || size is <= 0 or > 33554432) throw new InvalidDataException();

            var body = new byte[size];
            await input.ReadExactlyAsync(body);
            return JsonNode.Parse(body) as JsonObject ?? throw new InvalidDataException();
        }

        throw new InvalidDataException();
    }

    private Task ReplyAsync(Stream output, JsonNode id, object? result) => WriteAsync(output, new { jsonrpc = "2.0", id, result });

    private Task ErrorAsync(Stream output, JsonNode id, int code, string message) => WriteAsync(output, new { jsonrpc = "2.0", id, error = new { code, message } });

    private async Task WriteAsync(Stream output, object message)
    {
        var body = JsonSerializer.SerializeToUtf8Bytes(message);
        await _writer.WaitAsync();
        try
        {
            await output.WriteAsync(Encoding.ASCII.GetBytes($"Content-Length: {body.Length}\r\n\r\n"));
            await output.WriteAsync(body);
            await output.FlushAsync();
        }
        finally
        {
            _writer.Release();
        }
    }
}
