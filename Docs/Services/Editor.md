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

## Diagnose an unsaved contract

Preview 0.2 reports CODESVC001 at the first syntax error in a file and CODESVC002 at a property that would create a recursive default. Select an entry in Problems or Error List to open the DSL location. Try the following in a scratch file, then set Owner explicitly to null to break the cycle.

```codecontract
data Customer { Address Address; }
data Address { Customer Owner; }
```

With a trusted VS Code folder, the server looks for a single enclosing C# project and reads default contract files and a literal RootNamespace. It skips nested projects and build output. Without that context, including the initial Visual Studio adapter, it groups open contracts by directory. Keep related files open in this mode. Imported MSBuild properties, linked files and custom item lists require build verification. Compiler diagnostics in generated C# keep their original locations. The editor does not redirect arbitrary compiler errors.

## Discover types and operations

In preview 0.3, type the equals sign again or invoke completion after SurveyStatus. in this example. The server offers Draft and Published, with member documentation when supplied.

```codecontract
enum SurveyStatus { Draft, Published }
data Survey
{
    SurveyStatus Status = Draft;
}
```

Hover over inline, the synchronous marker or an operation name. The operation shows the generated request, return type and inferred REST method and name. Complex attribute expressions and host URL configuration can require a build to resolve. Completion works best with one declaration per line and accessible DSL types. The syntax-only installer continues to provide snippets.

## Find a declaration

Preview 0.4 supports F12 and Find All References for DSL types and enum members. Try F12 on a typed property and open the outline to see the file's declarations. References are local to the available DSL files and may miss aliases or embedded expressions.

VS Code registers workspace symbols for Ctrl+T. From a C# identifier, run Go to Contract Definition. This command searches by name and lets you choose among matches. Confirm the project and namespace. Native C# F12 remains with the C# extension. From DSL, C# lookup can use source in the same project or matching workspace symbols provided by the C# extension. Metadata-only symbols may be unavailable.

Visual Studio receives the language server's document, definition, folding, reference and workspace symbol capabilities. Native Ctrl+T participation and navigation from C# have not been verified there. The VS Code command is specific to that editor.

## Format a contract

Preview 0.5 uses the editor's Format Document and Format Selection commands. Enable format on save or on type in the editor if desired. Typing a semicolon or closing brace can format the current line. For example, int   Count=1; becomes int Count = 1; with indentation inside a data body.

The formatter keeps line endings and blank lines, skips partial selections and leaves incomplete files alone. It checks that the emitted C# stays identical before returning edits. Lines with quoted literals, attributes or comments may remain unchanged. In a known project the server reads indent_style and numeric indent_size from the project-level .editorconfig sections [*], [*.codecontract] and [**/*.codecontract]. Other rules depend on the editor's formatting options.

## Review a contract change

In preview 0.6, open a trusted VS Code folder with a single enclosing SDK-style project and save handwritten C# changes first. Invoke Rename Symbol on a DSL declaration. Review every proposed file, line and replacement. Cancel if the scope is incomplete. The server checks identifiers against generated C# and binds local C# references using Roslyn. Generated files are never edit targets.

Renaming GetItem to GetProduct also proposes GetProductRequest and GetProductResponse when their names are implied and their DSL declarations can be resolved. Explicit message names stay independent. Check inferred HTTP methods and routes, serialized member names and downstream clients. Build affected projects and run their tests after accepting. Use workspace undo to reverse the edit.

The server reads source in the contracts project. It does not load a full solution compilation, external references, linked sources or unsaved C# buffers. Avoid rename for those scenarios. Unresolved bindings or name conflicts can prevent a preview. The Visual Studio adapter has no trusted project context for this operation.

Use the light bulb on a recursive property to insert an explicit null initializer. Other actions can insert a summary or declare an operation's message type. Check whether a handwritten or imported type already exists before adding a declaration.

## Inspect generated code and routes

With the sample contract active in VS Code preview 0.7, run Preview Generated Contract C# or Preview Contract REST Operations. A read-only pane refreshes on DSL changes. The server uses its bundled emitter and flags unknown or different generator versions. Verify the matching build before relying on inferred defaults. SaveCustomer shows POST and PUT. The explicit put on SaveCustomer2 narrows it to PUT. The list shows operation names and excludes deployment URLs and bound parameters.

Enable codecontract.codeLens for method and async labels. Run Insert Contract Scaffold at an empty selection to insert a service, data type, message pair or CRUD operations. Both packages include the crud snippet for a contract body and message-pair for file scope. Use operation hover in Visual Studio. The preview panes and lens commands are currently VS Code features.

<!-- guide-end -->
