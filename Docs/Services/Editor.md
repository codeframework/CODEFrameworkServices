# Editing service contracts

The optional extensions share a .NET language server. Projects still build without them. See the [DSL reference](Contract%20DSL.md) for syntax and the [specification](../Specs/ContractDslExtensions.md) for planned work.

## Install a local preview

Use PowerShell 7 and a .NET 10 or newer SDK at the solution root. The server needs a .NET 10 runtime or a later compatible major version on PATH. The Visual Studio build uses the installed Windows IDE and .NET Framework 4.8 targeting pack.

```powershell
./Editor/Package.ps1 -Editor VSCode -Install
./Editor/Package.ps1 -Editor VisualStudio -Install
```

Choose the command for your editor. Omit the install switch to produce a VSIX under Editor/bin. Close Visual Studio before installation and follow the installer prompts. Reload VS Code after upgrading. Open Sample.Contracts/ISampleDslService.codecontract, check the language mode and try the data snippet.

The VS Code preview upgrades the existing code-framework.codecontract extension. Back up and move any manually installed Visual Studio CodeContract bundle out of the .vs/Extensions folder in your user profile to prevent duplicate registrations. Remove the preview through the editor extension manager. The existing syntax installer remains available for rollback.

## Check the server

The first packages used version 0.1.28 to upgrade 0.1.27. On Windows ARM64 the launch checks used Visual Studio 17.14 and VS Code 1.151.1. Visual Studio loaded the server in an experimental profile. VS Code activated and restarted it in an isolated profile. Other platforms, visual theme behavior and coexistence with third-party navigation providers require separate testing.

In VS Code, check CODE Framework Contracts in Output and run Restart Contract Server. In Visual Studio reopen the IDE after correcting a missing runtime. Grammar and snippet files are packaged separately from the server.

<!-- guide-end -->
