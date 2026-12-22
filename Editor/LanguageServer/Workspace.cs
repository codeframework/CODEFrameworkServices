using System.Text.Json.Nodes;
using Microsoft.CodeAnalysis.Text;
using static CODE.Framework.Services.Dsl.ContractParser;

namespace CODE.Framework.Services.Dsl.LanguageServer;

internal sealed record Document(string Uri, SourceText Text, int? Version, string Project)
{
    public ProjectCatalog? Catalog { get; init; }

    public ProjectInputs? Inputs => Catalog?.Get(Project);

    public ContractFile? Definition { get; private set; }

    public ContractSyntaxException? Error { get; private set; }

    public ContractFile? Recover(CancellationToken token)
    {
        if (Error == null) return Definition;
        var line = Text.Lines.GetLineFromPosition(Error.Span.Start);
        var repaired = Text.Replace(line.Span, new string(' ', line.Span.Length));
        try
        {
            return Parse(repaired, token);
        }
        catch (ContractSyntaxException)
        {
            return null;
        }
    }

    public void ParseStrict(CancellationToken token)
    {
        if (Definition != null || Error != null) return;
        try
        {
            Definition = Parse(Text, token);
        }
        catch (ContractSyntaxException exception)
        {
            Error = exception;
        }
    }

    public object Range(TextSpan span)
    {
        var lines = Text.Lines.GetLinePositionSpan(span);
        return new { start = new { line = lines.Start.Line, character = lines.Start.Character }, end = new { line = lines.End.Line, character = lines.End.Character } };
    }
}

internal sealed class Workspace
{
    private readonly Dictionary<string, Document> _open = new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
    private string[] _roots = [];
    private ProjectCatalog? _catalog;

    private ProjectCatalog Catalog => _catalog ??= new ProjectCatalog(_roots);

    internal static string LocalPath(Uri address)
    {
        var path = address.LocalPath;
        if (OperatingSystem.IsWindows() && path.Length > 3 && path[0] == '/' && char.IsAsciiLetter(path[1]) && path[2] == ':')
            return Path.GetFullPath(path[1..]);
        return path;
    }

    public void Configure(JsonNode? options)
    {
        if ((bool?)options?["initializationOptions"]?["useSolutionRoot"] == true)
        {
            if (Uri.TryCreate((string?)options?["rootUri"], UriKind.Absolute, out var solution) && solution.IsFile && !solution.IsUnc && Directory.Exists(LocalPath(solution)))
                _roots = [LocalPath(solution)];
            return;
        }

        if ((bool?)options?["initializationOptions"]?["trusted"] != true) return;
        _roots = options?["workspaceFolders"]?.AsArray().Select(folder => new Uri((string)folder!["uri"]!)).Where(uri => uri.IsFile && !uri.IsUnc).Select(LocalPath).ToArray() ?? [];
    }

    public string? Update(string method, JsonNode? parameters)
    {
        if (method == "workspace/didChangeWatchedFiles")
        {
            _catalog = null;
            foreach (var (name, document) in _open.ToArray())
                _open[name] = new Document(document.Uri, document.Text, document.Version, ProjectFor(name)) { Catalog = Catalog };
            return "";
        }

        if (method is not ("textDocument/didOpen" or "textDocument/didChange" or "textDocument/didClose" or "textDocument/didSave")) return null;
        var item = parameters?["textDocument"];
        if (item?["uri"]?.GetValue<string>() is not { } uri || !Uri.TryCreate(uri, UriKind.Absolute, out var address) || !address.IsFile) return null;
        var path = LocalPath(address);
        if (!path.EndsWith(".codecontract", StringComparison.OrdinalIgnoreCase)) return null;
        if (method == "textDocument/didClose") return _open.Remove(path) ? uri : null;
        if (method == "textDocument/didSave") return "";
        var version = (int?)item["version"];
        if (method == "textDocument/didChange" && (!_open.TryGetValue(path, out var old) || old.Version >= version)) return null;
        var text = method == "textDocument/didOpen" ? item["text"] : parameters?["contentChanges"]?.AsArray().LastOrDefault()?["text"];
        if (text == null) return null;
        var project = _open.TryGetValue(path, out var existing) ? existing.Project : ProjectFor(path);
        _open[path] = new Document(uri, SourceText.From(text.GetValue<string>()), version, project) { Catalog = Catalog };
        return "";
    }

    private string ProjectFor(string path)
    {
        var directory = Path.GetDirectoryName(path)!;
        if (Catalog.Owner(path) is { } owner) return owner.Path;
        if (Catalog.Shared(path)) return path + "#multiple-projects";
        try
        {
            for (var current = new DirectoryInfo(directory); current != null && _roots.Any(root => Inside(root, current.FullName)); current = current.Parent)
            {
                var projects = current.GetFiles("*.csproj");
                if (projects.Length == 1)
                {
                    var project = projects[0].FullName;
                    if (!path.EndsWith(".codecontract", StringComparison.OrdinalIgnoreCase)) return project;
                    if (!File.Exists(path) && Catalog.Get(project)?.DefaultItems == true) return project;
                    return path + "#excluded";
                }
                if (projects.Length > 1) break;
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }

        return directory;
    }

    public IEnumerable<string> CallerSources(string project, CancellationToken token) => Catalog.Get(project) is { Evaluated: true } inputs ? inputs.Sources : SourceFiles(project, token);

    public IEnumerable<string> ProjectsFor(string path)
    {
        var project = ProjectFor(path);
        if (!File.Exists(project)) yield break;
        yield return project;
        if (Catalog.Get(project) is { } inputs)
            foreach (var reference in inputs.References)
                yield return reference;
    }

    internal static bool Inside(string root, string path)
    {
        var relative = Path.GetRelativePath(root, path);
        return !Path.IsPathRooted(relative) && relative != ".." && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }

    public Document[] Snapshot() => _open.Values.ToArray();

    public Workspace Copy()
    {
        var copy = new Workspace { _roots = _roots, _catalog = _catalog };
        foreach (var pair in _open) copy._open.Add(pair.Key, pair.Value);
        return copy;
    }

    internal static IEnumerable<string> SourceFiles(string project, CancellationToken token)
    {
        if (!File.Exists(project)) yield break;
        foreach (var path in Enumerate(Path.GetDirectoryName(project)!, "*.cs", token, true)) yield return path;
    }

    internal static IEnumerable<string> Enumerate(string root, string pattern, CancellationToken token, bool stopAtProjects = false)
    {
        var options = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Hidden };
        var queue = new Stack<string>();
        queue.Push(root);
        while (queue.TryPop(out var folder))
        {
            token.ThrowIfCancellationRequested();
            foreach (var file in Directory.EnumerateFiles(folder, pattern, options)) yield return file;
            foreach (var child in Directory.EnumerateDirectories(folder, "*", options))
            {
                if (Path.GetFileName(child) is "bin" or "obj" or "node_modules" || Path.GetFileName(child).StartsWith('.')) continue;
                if (!stopAtProjects || !Directory.EnumerateFiles(child, "*.csproj", options).Any()) queue.Push(child);
            }
        }
    }

    public IEnumerable<Symbol> Search(string query, CancellationToken token)
    {
        var seen = new HashSet<string>(_open.Keys, _open.Comparer);
        static bool Searchable(string project) => !project.EndsWith("#excluded", StringComparison.Ordinal) && !project.EndsWith("#multiple-projects", StringComparison.Ordinal);
        var documents = Snapshot().Where(d => Searchable(d.Project)).ToList();
        foreach (var root in _roots)
        foreach (var path in Enumerate(root, "*.codecontract", token))
        {
            if (!seen.Add(path)) continue;
            var project = ProjectFor(path);
            if (Searchable(project))
                documents.Add(Catalog.Read(path, project));
        }

        foreach (var group in documents.GroupBy(d => d.Project))
        {
            var parameters = new JsonObject { ["textDocument"] = new JsonObject { ["uri"] = group.First().Uri } };
            var language = new Language(group.ToArray(), parameters, token);
            foreach (var symbol in language.Symbols)
                if (symbol.Name.Contains(query, StringComparison.OrdinalIgnoreCase)) yield return symbol;
        }
    }

    internal static (Document[] Files, string? Namespace) Load(IEnumerable<Document> buffers, CancellationToken token)
    {
        var files = buffers.ToDictionary(d => LocalPath(new Uri(d.Uri)), OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        var project = files.Values.First().Project;
        string? root = null;
        if (File.Exists(project))
        {
            try
            {
                var first = files.Values.First();
                root = first.Inputs?.Namespace;
                foreach (var path in first.Inputs?.Contracts ?? [])
                {
                    token.ThrowIfCancellationRequested();
                    if (!files.ContainsKey(path) && !first.Catalog!.Shared(path) && File.Exists(path))
                        files[path] = first.Catalog!.Read(path, project);
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Xml.XmlException)
            {
                Console.Error.WriteLine("Limited project context. Check file access and project XML.");
            }
        }

        foreach (var file in files.Values) file.ParseStrict(token);
        return (files.Values.ToArray(), root);
    }

    public static List<object> Analyze(Document[] snapshot, CancellationToken token)
    {
        var reports = new List<object>();
        foreach (var group in snapshot.GroupBy(d => d.Project))
        {
            var (files, root) = Load(group, token);
            var defaults = DataClassDefaults.Find(files.Select(f => f.Definition).OfType<ContractFile>(), root, token);
            var declarations = files.Select(f => f.Definition).OfType<ContractFile>().SelectMany(model =>
            {
                var ns = DataClassDefaults.NormalizeNamespace(model.DeclaredNamespace ?? root);
                var types = model.DataTypes.Select(t => (t.Name, t.Metadata)).Concat(model.Enums.Select(t => (t.Name, t.Metadata)));
                if (model.Contract != null) types = types.Append((model.Contract.Name, model.Contract.Metadata));
                return types.Select(t => (Name: DataClassDefaults.Qualify(ns, t.Name), t.Metadata));
            }).ToLookup(t => t.Name);
            foreach (var file in group)
            {
                token.ThrowIfCancellationRequested();
                var diagnostics = new List<object>();
                void Report(TextSpan span, string code, string message) => diagnostics.Add(new { range = file.Range(span), severity = 1, source = "CODE Framework", code, message });

                if (file.Error is { } error) Report(error.Span, "CODESVC001", error.Message);
                if (file.Definition is { } model)
                {
                    var ns = DataClassDefaults.NormalizeNamespace(model.DeclaredNamespace ?? root);
                    void CheckType(string name, DeclarationMetadata metadata)
                    {
                        var fullName = DataClassDefaults.Qualify(ns, name);
                        if (!metadata.NameSpan.IsEmpty && declarations[fullName].Skip(1).Any())
                            Report(metadata.NameSpan, "CS0101", $"Duplicate contract type '{fullName}'.");
                    }

                    if (model.Contract != null) CheckType(model.Contract.Name, model.Contract.Metadata);
                    foreach (var value in model.Enums) CheckType(value.Name, value.Metadata);
                    foreach (var data in model.DataTypes)
                    {
                        CheckType(data.Name, data.Metadata);
                        var names = new HashSet<string>();
                        foreach (var member in data.Members)
                        {
                            if (!names.Add(member.Name.TrimStart('@'))) Report(member.NameSpan, "CS0102", $"Duplicate member '{data.Name}.{member.Name}'.");
                            if (!defaults.IsCircular(DataClassDefaults.Qualify(ns, data.Name), member.Name)) continue;
                            var message = $"The implicit initializer of '{data.Name}.{member.Name}' would recursively construct data instances. Set a property in the cycle explicitly to null.";
                            Report(member.NameSpan, "CODESVC002", message);
                        }
                    }
                }

                reports.Add(new { uri = file.Uri, version = file.Version, diagnostics });
            }
        }

        return reports;
    }
}
