using System;
using System.Collections.Generic;
using System.ComponentModel.Composition;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.LanguageServer.Client;
using Microsoft.VisualStudio.Threading;
using Microsoft.VisualStudio.Utilities;
using StreamJsonRpc;

namespace CODE.Framework.Services.Dsl.VisualStudio;

[Export(typeof(ILanguageClient))]
[Export(typeof(Client))]
[PartCreationPolicy(CreationPolicy.Shared)]
[ContentType("codecontract")]
public sealed class Client : ILanguageClient, ILanguageClientCustomMessage2
{
    [Export]
    [Name("codecontract")]
    [BaseDefinition(CodeRemoteContentDefinition.CodeRemoteContentTypeName)]
    internal static ContentTypeDefinition ContentType = null;

    [Export]
    [FileExtension(".codecontract")]
    [ContentType("codecontract")]
    internal static FileExtensionToContentTypeDefinition Extension = null;

    public string Name => "CODE Framework Contracts";

    public IEnumerable<string> ConfigurationSections => null;

    public object InitializationOptions => new { useSolutionRoot = true };

    public object MiddleLayer => null;

    public object CustomMessageTarget => null;

    internal JsonRpc ConnectionRpc { get; private set; }

    public Task AttachForCustomMessageAsync(JsonRpc rpc)
    {
        ConnectionRpc = rpc;
        return Task.CompletedTask;
    }

    public IEnumerable<string> FilesToWatch => new[] { "**/*.csproj", "**/*.codecontract", "**/*.codecontract.inputs", "**/*.props", "**/*.targets" };

    public bool ShowNotificationOnInitializeFailed => true;

    public event AsyncEventHandler<EventArgs> StartAsync;

    public event AsyncEventHandler<EventArgs> StopAsync;

    public Task OnLoadedAsync() => StartAsync.InvokeAsync(this, EventArgs.Empty);

    internal async Task RestartAsync()
    {
        await StopAsync.InvokeAsync(this, EventArgs.Empty);
        await StartAsync.InvokeAsync(this, EventArgs.Empty);
    }

    public Task OnServerInitializedAsync() => Task.CompletedTask;

    public Task<InitializationFailureContext> OnServerInitializeFailedAsync(ILanguageClientInitializationInfo info) =>
        Task.FromResult(new InitializationFailureContext { FailureMessage = "Check that the .NET 10 runtime is installed." });

    public Task<Connection> ActivateAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var directory = Path.GetDirectoryName(typeof(Client).Assembly.Location);
        var server = Path.Combine(directory, "Server", "CODE.Framework.Services.Dsl.LanguageServer.dll");
        var process = Process.Start(new ProcessStartInfo("dotnet.exe", $"\"{server}\"")
        {
            WorkingDirectory = directory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardInput = true
        });
        return Task.FromResult(new Connection(process.StandardOutput.BaseStream, process.StandardInput.BaseStream));
    }
}
