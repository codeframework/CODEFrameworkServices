# Editing service contracts

The **0.9.3 preview** adds editor support for `.codecontract` files. Both extensions share a .NET language server. Projects still build without them. See the [DSL reference](Contract%20DSL.md) for syntax and the [specification](../Specs/ContractDslExtensions.md) for release criteria.

| Feature | VS Code | Visual Studio |
| --- | --- | --- |
| Diagnostics, completion, Quick Info, DSL navigation and formatting | Editor providers | Language server capabilities |
| C# to DSL | Definition provider and command | Native C# navigation remains with Visual Studio |
| Find declarations | Ctrl+T and outline | Workspace and document symbol responses, host integration pending verification |
| Rename | Contracts and direct C# callers with [workspace undo](#undo-a-contract-rename) | Disabled pending safe preview and undo integration |
| Generated C# and route previews | Read-only documents | Editor margin, adapter tested, UI check pending |
| Scaffolding | Command and snippets | Snippets |
| Operation labels | Optional CodeLens | Use Quick Info |

## Install a local preview

Use PowerShell 7 and a .NET 10 or newer SDK at the solution root. The server needs a .NET 10 runtime or a later compatible major version on PATH. The Visual Studio build uses the installed Windows IDE and .NET Framework 4.8 targeting pack.

```powershell
./Editor/Package.ps1 -Editor VSCode -Install
./Editor/Package.ps1 -Editor VisualStudio -Install
```

Choose the command for your editor. Omit the install switch to produce a VSIX under Editor/bin. Close Visual Studio before installation and follow the installer prompts. Reload VS Code after upgrading. Open Sample.Contracts/ISampleDslService.codecontract, check the language mode and try the data snippet.

The VS Code preview upgrades the existing code-framework.codecontract extension. Back up and move any manually installed Visual Studio CodeContract bundle out of the .vs/Extensions folder in your user profile to prevent duplicate registrations. Remove the preview through the editor extension manager. The existing syntax installer remains available for rollback.

## Check the server

The first packages used version 0.1.28 to upgrade 0.1.27. On Windows ARM64 the launch checks used Visual Studio 17.14 and VS Code 1.151.1. Visual Studio loaded the server in an experimental profile. VS Code activated and restarted it in an isolated profile. The 0.9.3 preview also passed navigation and undo checks with Microsoft C# 11.10.7. Other platforms, themes and provider combinations need separate testing.

In VS Code, check CODE Framework Contracts in Output and run Restart Contract Server. In Visual Studio use Restart contract server below the contract editor or reopen the IDE after correcting a missing runtime. Grammar and snippet files are packaged separately from the server.

## Diagnose an unsaved contract

Preview 0.2 reports CODESVC001 at the first syntax error in a file and CODESVC002 at a property that would create a recursive default. Select an entry in Problems or Error List to open the DSL location. Try the following in a scratch file, then set Owner explicitly to null to break the cycle.

```codecontract
data Customer { Address Address; }
data Address { Customer Owner; }
```

Without a trusted VS Code folder or a local solution root supplied by Visual Studio, the server groups open contracts by directory. Keep related files open in this mode.

The editor also detects duplicate type and member names at DSL identifiers. With the updated generator, compiler errors on generated declarations point to the original DSL file and line. See [compiler diagnostic locations](Contract%20DSL.md#compiler-diagnostic-locations). The extension alone cannot change the compiler's output.

## Refresh project inputs

Build the contracts project with the updated generator package after changing file membership, imports or project references. The server reads the last build's `obj/<project>.csproj.<framework>.codecontract.inputs` file. It uses the root namespace, selected contracts, handwritten C# files and references. Unsaved contracts override their disk copies. If a watcher misses the build, restart the contract server.

Keep linked files inside the opened workspace. A contract shared between projects has no single owner and is isolated. Completion can suggest public, top-level, non-generic types in imported namespaces from referenced assemblies in the workspace or local NuGet cache. The server reads metadata without executing the libraries.

For a multi-target project, build all target frameworks. The editor uses contracts, C# files and reference paths present in every available target list. For example, a shared declaration is visible in a project targeting .NET Standard 2.0 and .NET 10, while a .NET 10-only declaration stays out of shared completion. Different root namespaces have no common default. Clean stale indexes after removing a target. Rename stays disabled with multiple lists.

With no index or a custom intermediate directory, the server estimates membership from the project XML, including common exclusions and literal AdditionalFiles paths. It does not run MSBuild. Check conditional items and imported settings against the build. To stop writing local input lists, set `WriteCodeContractEditorInputs` to `false` and clean old indexes. They contain absolute local paths and belong in ignored build output.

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

If a referenced library declares the public enum `Shipping.State`, the editor can use the assembly metadata to show its name and assembly on hover. Try completion immediately after the equals sign or the dot in this example after building the project.

```codecontract
using Status = Shipping.State;
data Order {
    Status Current = Status.Ready;
}
```

## Find a declaration

Try F12 on a typed property and open the outline to see the file's declarations. Find All References searches the available DSL files. In a known project it also looks for bound uses in that project and direct C# callers in the workspace. Transitive references and embedded expressions can be missing.

VS Code registers workspace symbols for Ctrl+T. Open the repository folder and try F12 on ISampleDslService in SampleDslService.cs. For a trusted workspace the provider checks the active C# project and direct project references. It offers a DSL location when Roslyn binds the identifier to a generated symbol. Other providers may offer additional destinations.

If F12 cannot resolve an identifier, run **Go to Contract Definition**. This command searches by name and lets you choose among matches. Confirm the project and namespace. From DSL, try F12 on BaseServiceResponse in the sample with the repository open. The server searches local and directly referenced C# projects for visible declarations and follows type aliases. Include both projects in the workspace. Metadata alone can provide hover and completion without a source location.

Visual Studio receives the language server's document, definition, folding, reference and workspace symbol capabilities. Native Ctrl+T participation and navigation from C# have not been verified there. The VS Code command is specific to that editor.

## Format a contract

Preview 0.5 uses the editor's Format Document and Format Selection commands. Enable format on save or on type in the editor if desired. Typing a semicolon or closing brace can format the current line. For example, int   Count=1; becomes int Count = 1; with indentation inside a data body.

The formatter keeps line endings and blank lines, skips partial selections and leaves incomplete files alone. It checks that the emitted C# stays identical before returning edits. Lines with quoted literals, attributes or comments may remain unchanged. In a known project the server reads indent_style and numeric indent_size from the project-level .editorconfig sections [*], [*.codecontract] and [**/*.codecontract]. Other rules depend on the editor's formatting options.

## Review a contract change

Open a trusted VS Code folder with a single enclosing SDK-style project and save handwritten C# changes first. Invoke Rename Symbol on a DSL declaration. Review every proposed file, line and replacement. Cancel if the scope is incomplete. The server checks identifiers against generated C# and binds C# references separately for each direct caller using Roslyn. Generated files are never edit targets.

Renaming GetItem to GetProduct also proposes GetProductRequest and GetProductResponse when their names are implied and their DSL declarations can be resolved. Explicit message names stay independent. Check inferred HTTP methods and routes, serialized member names and downstream clients. Build affected projects and run their tests after accepting. Use workspace undo to reverse the edit.

Open the folder containing both projects to include callers with a direct ProjectReference. For example, renaming Customer.Count to Total also updates a bound customer.Count in a caller that imports Customer through an alias. A different type's Count stays unchanged. Save C# files in the affected projects first. If a document changes during review, request a fresh preview.

Check transitive callers, external clients, generated code and conditional builds separately. A direct caller with its own DSL files or incomplete project inputs can block the operation. A project newer than its input list, multiple target indexes, shared contracts, unresolved bindings or name conflicts can prevent a preview. Visual Studio rename remains disabled pending preview and undo checks.

Use the light bulb on a recursive property to insert an explicit null initializer. Other actions can insert a summary, import a namespace, qualify a type or declare an operation's message type. Check whether a handwritten or imported type already exists before adding a declaration. A simple inline request such as `GetItem({ inline id Id });` can be extracted when moving it to a named declaration preserves the emitted C#.

## Undo a contract rename

In VS Code, an accepted rename is one workspace edit. For example, renaming `Customer.Id` to `Number` changes the contract declaration and bound uses such as `customer.Id` in C#. With a changed file active, use **Undo** once to restore the declaration and the callers together. **Redo** reapplies the rename. You can start from either language.

- An earlier unsaved DSL change stays in the buffer after Undo. A later edit in the active file has its own undo step. Undo that edit first to reach the rename.
- If you saved the renamed files, Undo restores the editor buffers. Save the restored files again and rebuild the affected projects to update the files on disk and regenerate C#.
- Review the affected files before confirming. Undo covers the files in the workspace edit. External callers, published APIs and deployed endpoints are outside its scope.

You can include a caller that has no open tab. In the 0.9.3 VS Code checks, Undo from the contract also restored a caller whose tab was closed after saving. Reopen the caller to review it and save all restored files. These checks cover one editor session. Undo history across restarts or external file changes is unverified. Visual Studio rename remains disabled pending verification of its own preview and undo behavior.

## Inspect generated code and routes

With the sample contract active in VS Code preview 0.7, run Preview Generated Contract C# or Preview Contract REST Operations. A read-only pane refreshes on DSL changes. The server uses its bundled emitter and flags unknown or different generator versions. Verify the matching build before relying on inferred defaults. SaveCustomer shows POST and PUT. The explicit put on SaveCustomer2 narrows it to PUT. The list shows operation names and excludes deployment URLs and bound parameters.

In Visual Studio, use **Generated C#** or **REST operations** below the contract editor. Hide preview collapses the read-only pane. In VS Code enable `codecontract.codeLens` for method and async labels and, with project context, local C# reference counts. Run Insert Contract Scaffold at an empty selection to insert a service, data type, message pair or CRUD operations. Both packages include the crud snippet for a contract body and message-pair for file scope.

## Upgrade or roll back

Run `./Editor/Verify.ps1 -VSCodeHost` for a clean installation in a disposable profile. To check an upgrade, append `-UpgradeFrom 0.9.0` if you have that trusted local archive. The check installs the earlier package first, verifies the updated version and settings, runs editor tests, removes the extension and rebuilds Sample.Contracts. It leaves your regular VS Code profile alone.

After a successful run, check `Editor/bin/<version>/verification.json` for the tested archive sizes and SHA-256 hashes. Compare the hashes with `Get-FileHash` before reusing a package. A rebuild can change the archive even at the same version.

Each build places both archives under `Editor/bin/<version>` when you build both targets. Keep a copy of each known-good version outside the build directory. Rebuilding a version replaces that version's local archives. Install a later VSIX over the existing extension and restart the editor. To roll back, uninstall the preview in the extension manager, restart, then install the archived VSIX for that editor. Do not install one editor's archive in the other.

For syntax-only support, uninstall the extension before running the [original installer](Contract%20DSL.md#highlight-and-complete-contracts-in-an-editor). Removing the extension leaves the project and generator configuration unchanged.
