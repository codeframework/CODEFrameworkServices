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

namespace CODE.Framework.Services.Dsl.VisualStudio;

[Export(typeof(ILanguageClient))]
[ContentType("codecontract")]
public sealed class Client : ILanguageClient
{
    [Export]
    [Name("codecontract")]
    [BaseDefinition(CodeRemoteContentDefinition.CodeRemoteContentTypeName)]
    internal static ContentTypeDefinition ContentType;

    [Export]
    [FileExtension(".codecontract")]
    [ContentType("codecontract")]
    internal static FileExtensionToContentTypeDefinition Extension;

    public string Name => "CODE Framework Contracts";

    public IEnumerable<string> ConfigurationSections => null;

    public object InitializationOptions => null;

    public IEnumerable<string> FilesToWatch => null;

    public bool ShowNotificationOnInitializeFailed => true;

    public event AsyncEventHandler<EventArgs> StartAsync;

    public event AsyncEventHandler<EventArgs> StopAsync;

    public Task OnLoadedAsync() => StartAsync.InvokeAsync(this, EventArgs.Empty);

    public Task OnServerInitializedAsync() => Task.CompletedTask;

    public Task<InitializationFailureContext> OnServerInitializeFailedAsync(ILanguageClientInitializationInfo info) => Task.FromResult(new InitializationFailureContext { FailureMessage = "Check that the .NET 10 runtime is installed." });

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
