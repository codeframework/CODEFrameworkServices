# CODE Framework Services Contract DSL extensions for Visual Studio and VS Code

**Implementation specification · Preview 0.8.2 · December 22, 2026**

See the [editor guide](../Services/Editor.md) for current behavior and the [preview verification record](#preview-verification-record) for release status. The milestones below retain the original target scope.

The first usable release should let a developer install either extension, edit a .codecontract file, see errors as they type and choose a valid enum value without building. Later releases add navigation across DSL and C# files, formatting, safe refactoring and previews.

The repository copy in Docs/Specs/ContractDslExtensions.md is authoritative. The Evernote copy records the proposal. The feature brief comes from “CODE Framework Service Contract DSL” and the December 22 implementation plan. Milestones describe work in sequence. Version targets refer to the extensions independently of the framework packages.

## Scope and compatibility

The [Contract DSL reference](../Services/Contract%20DSL.md) describes the current language and optional installer. The existing Editor folder supplies TextMate syntax, snippets, configuration, a Visual Studio theme mapping and a VS Code manifest. Keep these assets shared and retain the installer during migration.

Support Visual Studio on Windows and desktop VS Code. Record the tested IDE versions, operating systems, processor architectures, runtime requirements and compatible generator versions before releasing each package. Web and remote extension hosts are outside the initial scope. No milestone introduces DSL syntax, including the suggested base response shorthand.

A contracts project must build with neither extension installed. Preserve public signatures, generated attributes, defaults, serialized names, REST mappings, generator diagnostics and incremental build behavior. Keep editor dependencies out of application and analyzer packages. Obtain individual approval before adding external packages.

## Architecture and ownership

Use two editor clients and one C# language server communicating over the Language Server Protocol (LSP) on standard input and output. Keep protocol traffic separate from logs. Proposed component names below share the CODE.Framework.Services.Dsl prefix.

- **Language** owns parsing, source spans, documentation, symbol resolution and rules shared with the existing generator. Start by sharing internal source where practical. If extracting an assembly, verify analyzer loading in a clean consumer and measure package size and dependencies.
- **The existing generator** retains its Roslyn entry point and emission responsibilities. Reuse ContractParser, ContractDocumentation, DataClassDefaults and ContractEmitter logic. Keep strict build parsing separate from editor recovery.
- **LanguageServer** manages document versions, project context, indexing, cancellation and LSP requests. Run one instance per workspace with separate project indexes. Never load or execute a project's generator binary to preview a contract.
- **VisualStudio and VSCode** own file association, activation, server discovery, commands and editor-specific C# integration. Negotiate capabilities independently. Keep the grammar and snippets available if the server fails.
- **LanguageServer.Tests** exercises the shared model and protocol using real documents and versioned edits. Keep build compatibility coverage in CODE.Framework.Services.Tests.

### Workspace and source mapping

Use the project's effective AdditionalFiles, RootNamespace, imports, aliases and references where available. Respect editor trust settings. Without trusted project context, provide local syntax services, identify the reduced mode and suppress speculative missing-type errors. A linked file may have different meanings in different projects. Resolve it in the active context or ask the developer to choose when ambiguous.

Overlay open buffers on saved files. Reparse changed documents, invalidate dependents and cancel superseded requests. Discard stale responses. On close, reload saved text or remove a deleted file. Preserve accurate ranges across CRLF, LF and non-ASCII text using negotiated position encoding.

Map each generated symbol to project, fully qualified identity, declaration kind, source URI, identifier span and snapshot version. Map implied message names to their originating operation when no explicit declaration exists. Distinguish handwritten types from generated ones. Never infer identity from a matching short name alone. Revalidate mappings before navigation or edits.

## Milestone 1 — Installable extensions

**Target 0.1 · 3–5 engineering days**

Package a separate VSIX for each editor. Preserve the VS Code language ID codecontract and scope source.codecontract. Register snippets, comments, indentation, folding, bracket pairs and a contract icon where the host and theme permit. Improve coloring for descriptions, summaries, attributes, comments and embedded C#.

Prototype C# F12 and native workspace symbol search in both editors using Sample.Contracts/ISampleDslService.codecontract and a handwritten consumer. Record extension points, prerequisites, conflicts with C# tooling and fallback behavior for each host. Decide how to locate or bundle the server runtime and compare install sizes.

**Acceptance.** Install both packages on clean profiles with default settings. Open the sample, expand a snippet, interrupt and restart the server, then close the workspace. Verify recovery, useful logs without contract contents, no orphan process and no duplicate registrations after migration from the installer.

## Milestone 2 — Live diagnostics

**Target 0.2 · 5–10 engineering days**

Recover incomplete declarations without losing subsequent valid symbols. Publish syntax errors and recursive initializer diagnostics with the generator's CODESVC001 and CODESVC002 identifiers and ranges. Deduplicate live and build reports where the host permits. Check duplicate declarations, enum defaults, URL positions and unresolved names only when the relevant rules and context are known. Distinguish editor advice from compiler errors.

**Acceptance.** Introduce a syntax error and a two-file initializer cycle. Verify both locations against a build, open each from the error list, correct the buffers without saving and confirm stale errors clear. For generated C# errors with reliable mappings, double-click must open the DSL span. Preserve the original diagnostic and generated location when a mapping is ambiguous.

## Milestone 3 — Completion and Quick Info

**Target 0.3 · 4–7 engineering days · First usable preview**

Offer declarations and imports at file scope, operations and verbs in contracts, types and modifiers in property positions, and documentation keys in front matter. Include accessible DSL and C# types. Support manual invocation and automatic triggers. Suppress irrelevant suggestions inside prose, comments and strings.

```codecontract
enum SurveyStatus { Unspecified, Draft, Published }

data Survey
{
    SurveyStatus Status = Unspecified;
}
```

Delete the initializer value and retype the equals sign. Offer Unspecified, Draft and Published immediately, including member documentation where present. Typing SurveyStatus. must offer the same members. Respect aliases, nullable types and cross-file declarations. Insert only the missing text.

**Acceptance.** Repeat the scenario in both editors without building. Test automatic and manual completion, insertion and undo. Hover over inline and the synchronous marker > to see their meanings. During entry, show expected types and documentation. Operation hover must match the emitted signature, async shape and effective REST mapping.

## Milestone 4 — Navigation and search

**Target 0.4 · 7–15 engineering days**

Provide F12 within and across DSL files for declarations, type references and enum values. Resolve BaseServiceResponse to handwritten C# or metadata. From C# references to generated interfaces, methods, message types and properties, prefer their original DSL declarations. Preserve ordinary C# navigation for unrelated symbols.

Provide document outline, folding, Find All References, Ctrl+T workspace search and Peek Definition where available. Index closed files and avoid duplicate generated entries. If the host cannot redirect native F12, expose Go to Contract Definition. Provide a contract search command if native search cannot include DSL symbols. Record native gaps separately from fallback results.

**Acceptance.** Test both directions using the sample and two projects with identically named types. Verify closed files, unsaved edits, ambiguous references, deletion and project switches. Record native, fallback or unavailable for each host and feature. A fallback does not count as successful native integration.

## Milestone 5 — Formatting

**Target 0.5 · 3–5 engineering days**

Implement document and selection formatting, format on save and on-type formatting after a semicolon or closing brace. Honor editor settings and applicable .editorconfig indentation and newline preferences. Limit on-type edits to the completed construct. Preserve comments, intentional grouping, documentation whitespace, embedded C# and literal contents.

**Acceptance.** A second pass makes no edits. Compare emitted contracts before and after formatting. Test tabs, spaces, incomplete input, multiline descriptions and selection boundaries. Skip regions that cannot be formatted safely. One undo restores the prior text.

## Milestone 6 — Rename and code actions

**Target 0.6 · 6–12 engineering days**

Resolve references semantically for interfaces, operations, explicit and implied messages, data classes, fields, properties, enums and enum members. Preview affected DSL and handwritten C# files. Identify inferred request and response names, route changes, serialized names and public API impact. Keep explicit names independent unless the developer selects them. Never edit generated files.

Offer fixes for missing types or imports, ambiguous references, recursive initializers and missing documentation. Support extracting inline messages into named contracts when the resulting shape is understood.

**Acceptance.** Rename an operation with implied messages, then one with explicit messages. Verify only bound references change, preview wire differences and build the affected consumers. Reject collisions, stale versions and incomplete reference coverage before writing. Test cancellation and workspace undo. Disable unsafe cross-language edits on hosts that cannot apply them consistently.

## Milestone 7 — Contract previews and scaffolding

**Target 0.7 · 4–8 engineering days**

Offer a read-only generated C# view, REST mapping preview, optional CodeLens for method, async shape and reference count, and commands to scaffold a service, CRUD group, message pair or data contract. Refresh previews from unsaved changes. Identify unresolved host configuration and generator version mismatches. Never invent a base URL or display stale output as current.

**Acceptance.** Compare generated output with a build of the same input. Verify the sample's SaveCustomer exposes POST and PUT while SaveCustomer2 exposes only PUT. Verify scaffolded contracts compile and existing files are never overwritten.

## Milestone 8 — Distribution and maintenance

**Target 1.0 · 3–6 engineering days**

Automate packaging, versioning and release checks for both marketplaces. Document installation, upgrade, removal, migration from the PowerShell installer, compatibility, troubleshooting and known limitations. Verify clean installation and upgrades before publishing. Retain previous packages for rollback.

**Acceptance.** Run the full matrix below, record package and installed sizes, and verify an uninstall leaves CLI builds and user settings intact. Publish only after release approval. Keep the guide, examples, test instructions and changelog aligned with shipped behavior.

## Verification and release decisions

- **Generator compatibility.** Run dotnet test CODE.Framework.Services.Tests/CODE.Framework.Services.Tests.csproj and the existing Test-DslPackage.ps1 consumer checks. Compare emitted files, public signatures, attributes, diagnostic spans and incremental invalidation with the baseline.
- **Protocol.** Exercise initialize, open, edit, save, close, cancellation and shutdown over a real server process. Include malformed input, concurrent edits, stale responses and project reloads. Use bounded waits and explicit synchronization.
- **Editor integration.** Repeat milestone scenarios in each supported editor with default settings and the supported C# tooling. Include missing runtime, incompatible generator and server failure cases. Verify the existing highlight.js tests and shared snippets when assets change.
- **Performance.** Record machine configuration, workspace size, cold startup, indexing time, peak memory and median and 95th percentile completion and diagnostic latency. Establish budgets from the Milestone 1 baseline before the first usable preview. Block releases on unexplained regressions against those budgets.
- **Evidence.** Attach test results and per-editor limitations to each release record. Keep native C# navigation, workspace search, generated error mapping and cross-language undo as explicit decisions until proven on each host.

The initial estimate is **35–68 engineering days** across eight milestones. Revisit the range after the Milestone 1 integration experiments. The first preview requires Milestones 1 through 3. Later milestones depend on reliable symbol identity and project context, particularly for edits spanning multiple files.

## Preview verification record

The 0.8.2 packages are local previews. Framework 2.4.8 and the extensions have independent versions. Both packages include the shared server and existing Roslyn and Markdig dependencies. VS Code uses its built-in APIs and Node streams. Visual Studio uses the installed IDE assemblies. Neither adapter adds a runtime dependency to a contracts application.

| Check | Observed result on Windows ARM64 |
| --- | --- |
| Existing Services tests | 374 passed |
| Editor protocol and client tests | 16 passed, including cancellation, stale edits, identifier ranges, mixed-language references and renames |
| Highlight.js tests | 20 passed |
| NuGet smoke test | Generator registration, implicit and explicit inputs and downstream consumer compilation passed |
| VS Code 1.151.1 | Isolated installation, activation, restart, workspace search, outline, hover, C# definition lookup, generated pane and removal passed |
| Visual Studio 17.14 | Experimental installation and launch tested during development. The 0.8.2 adapter started its packaged server and retrieved generated code and both Save routes in a headless check |
| VSIX size | VS Code 3.82 MB archived and 10.53 MB expanded. Visual Studio 3.84 MB archived and 10.54 MB expanded |

One 100-document run on a Snapdragon X 12-core X1E80100 recorded 104 ms startup, 68 ms indexing and 66 MB peak working set. Across 20 edits, median and 95th percentile times were 1.6 and 2.7 ms for completion and 94 and 99 ms for diagnostics including debounce. The fixture uses small in-memory contracts. Disk-heavy solutions and full IDE latency require separate measurement. The thresholds in Editor/Tests/performance.cjs are provisional review limits.

### 0.9.0 verification

On Windows ARM64, 378 Services tests, 18 editor tests, the NuGet consumer, both package checks, the headless Visual Studio adapter and isolated VS Code installation, host and removal passed. Coverage includes mapped compiler locations, explicit and excluded inputs, linked files, assembly completion, refreshed build selection and conservative rename refusal.

With 300 disk files in three projects and one open overlay, initial symbol search took 332 ms and peak server working set was 81 MB. Over 20 edits, median and 95th percentile completion took 4.3 and 10.4 ms. Diagnostics took 94 and 99 ms including debounce. This synthetic fixture measures the server separately from UI latency.

### 0.9.1 verification

All 19 protocol tests passed, including direct callers through C# aliases and shadowed types. The isolated VS Code host preserved a second test definition provider, rejected stale changes and dirty C# sources, and applied and undid a single-file workspace edit. The host test supplies the preview decision. Cross-language undo, the native confirmation dialog and coexistence with production C# tooling still need integration checks.

The 0.9.0 to 0.9.1 VS Code upgrade passed on Windows ARM64. The isolated extension list showed just the expected version, removal cleared the registration, the test settings hash stayed unchanged and Sample.Contracts rebuilt after removal. All 20 highlighting tests passed. Package identity and versioned archive hashes matched for both targets.

| 0.9.1 package | Archive bytes | Expanded bytes | Installed file bytes |
| --- | ---: | ---: | ---: |
| VS Code | 3,830,831 | 10,547,661 | 10,546,860 |
| Visual Studio | 3,851,484 | 10,561,585 | Pending native installation |

### 0.9.2 complex solution checks

On Windows ARM64, 22 editor tests and 378 Services tests passed alongside NuGet consumption, both VSIX checks, the headless Visual Studio adapter and an isolated VS Code upgrade from 0.9.0. Archive sizes were 3,835,246 bytes for VS Code and 3,855,902 bytes for Visual Studio. VS Code installed 10,556,088 bytes.

A real .NET Standard 2.0 and .NET 10 build used imported properties, linked contracts and C# files, target-specific selections and an aliased enum from a separate assembly. The server exposed shared inputs and refused multi-target rename. Three workspace folders exercised duplicate type names, namespace aliases, ambiguous imports, shadowing, changed project references, unsaved edits and deletion. The sample resolved BaseServiceResponse to the framework source. These are server checks. Visual Studio integration remains a separate check.

### 0.9.3 cross-language undo

The 0.9.3 packages passed all 22 editor tests, headless Visual Studio adapter checks and isolated VS Code upgrade from 0.9.0. The VS Code archive was 3,835,369 bytes and installed 10,556,365 bytes. The Visual Studio archive was 3,855,878 bytes.

Two disposable VS Code 1.151.1 profiles on Windows ARM64 exercised the same two-project solution, with and without the installed Microsoft C# 11.10.7 extension. Tests used the packaged server and review function, supplied the approval decision, applied the resulting workspace edit and invoked native Undo and Redo. They did not interact with the confirmation dialog.

| Scenario | Verified result |
| --- | --- |
| Property rename | One Undo from C# restored both open documents. Redo reapplied the edit and Undo from DSL restored both again. |
| Type rename with a direct caller | Three open files changed together. Undo from the caller preserved an earlier unsaved DSL comment and kept a later C# edit in its own step. |
| Saved operations | Both implied and explicit message cases compiled after saving the rename and after undoing, saving and rebuilding. Explicit message names stayed unchanged. |
| Closed caller tab | A caller started outside the open documents. Undo and Redo worked from the DSL. After saving and closing the caller tab, Undo from the DSL restored both files. Reopening and saving the caller restored the original text on disk. |
| C# coexistence | Handwritten types and properties resolved to C#. Generated types and properties resolved to DSL. Type navigation survived restarting the contract server. |

### Remaining release checks

- Verify the Visual Studio margin, native Ctrl+T, C# navigation, diagnostics, installation, upgrade and removal together on the final build. The interactive check stopped at the IDE account prompt. Check the VS Code confirmation dialog, additional C# tooling and other supported desktop configurations.
- Check target selection when only some frameworks have been built and navigation for metadata without local source. Test solution-wide rename coverage and cross-language undo before enabling Visual Studio rename.
- Recheck the current release on representative large solutions, record observed limitations and preserve rollback packages. Verify publisher ownership, marketplace metadata and signing requirements for each target. Obtain release approval before uploading either package.
