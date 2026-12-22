# Services changelog

## 2.4.8

- Extended 0.9.3 undo checks to initially unopened C# callers and saved files with closed tabs.
- Verified VS Code workspace undo and redo for mixed DSL and C# edits across two projects in preview 0.9.3. Fixed false stale-source warnings when C# files contain mixed line endings.
- Improved multi-target completion, referenced enum Quick Info and C# navigation across projects with duplicate type names in the 0.9.2 editor preview.
- Added an isolated VS Code upgrade and removal test, settings preservation and CLI rebuild checks, and a local verification report for both VSIX archives.
- Extended references and VS Code rename to direct C# project callers in preview 0.9.1. Unsaved C# changes in the analyzed files block rename.
- Added [build-selected editor inputs](../Services/Editor.md#refresh-project-inputs) for linked files, exclusions and assembly completion in the 0.9.0 preview.

- Mapped compiler diagnostics on generated declarations to [contract source lines](../Services/Contract%20DSL.md#compiler-diagnostic-locations), with an opt-out for generated locations.
- Added 0.8.2 preview packaging and verification, Visual Studio preview controls, VS Code C# definition lookup, local references and additional code actions. Corrected identifier locations for implied string properties.
- Added read-only VS Code previews and shared CRUD and message-pair snippets.
- Added contract code actions and a VS Code rename preview for supported project layouts.
- Added document, selection and on-type formatting with generated output checks.
- Added contract outline, search, references, folding and definition lookup.
- Added enum completion and operation Quick Info in the editor previews.
- Added live DSL syntax and recursive initializer diagnostics to the editor previews.
- Added [local editor previews](../Services/Editor.md) with shared syntax assets and language server startup.
- Added the [implementation specification for Visual Studio and VS Code contract extensions](../Specs/ContractDslExtensions.md).
