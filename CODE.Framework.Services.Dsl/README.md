# CODE Framework Services contract DSL

Install this package and `CODE.Framework.Services.Contracts` in the C# class library that owns your service contracts. Keep the DSL package private so it stays in the project that generates the code.

```xml
<PackageReference Include="CODE.Framework.Services.Dsl" Version="VERSION" PrivateAssets="all" />
<PackageReference Include="CODE.Framework.Services.Contracts" Version="VERSION" />
```

Use matching release versions for both references. Add a `.codecontract` file to the project or a subdirectory and run `dotnet build`. NuGet registers the source generator and includes the contract files automatically.

Follow the [installation walkthrough and first build](https://docs.codeframework.io/Services/Contract-DSL#enable-the-generator) for a complete example. The same reference covers syntax, file discovery settings, and optional editor highlighting.

## Build after cloning

Run `dotnet --version` from the solution directory, then `dotnet restore` and `dotnet build`. A normal build also restores packages automatically. Use .NET SDK 9.0.300 or newer with Roslyn 4.14 or newer. The framework checkout and its tests require .NET 10 or later. The compiler runs on the build machine regardless of the contracts library's target. For .NET Standard projects the package defaults an unset language version to C# 12 for collection expressions. Check explicit `LangVersion` settings if you see language feature errors.

NuGet imports the package's MSBuild files and registers the generator and its private Markdig dependency as analyzer assets. No extension or global tool is required. Editor extensions provide optional highlighting and completion. If types are missing, start with the first restore or compiler error. Check `global.json`, feed access, the owning project's direct references, and the file list in `obj/<project>.csproj.<framework>.codecontract.inputs`. For a detailed trace, rebuild with `dotnet build -t:Rebuild -v:diag` and check the compiler's analyzer and additional file arguments.

## Generated code

Open `Contract.*.g.cs` under `obj/<configuration>/<framework>/generated/CODE.Framework.Services.Dsl/CODE.Framework.Services.Dsl.ContractGenerator/`. These inspection copies are disposable. Keep them out of Git and edit the contract. Use Go To Definition in a generator-aware IDE or inspect the copies to check generated names, initializers and metadata. For debugging generated C# locations, rebuild in Debug with `-p:MapCodeContractDiagnostics=false`. By default mapped diagnostics point to the declaration.

| MSBuild property | Behavior |
| --- | --- |
| `CodeFrameworkDslInstalled` | Reports that the package targets loaded. It does not prove generation ran. |
| `CodeFrameworkDslEnableValidation` | Defaults to true. Set false to bypass package checks and the internal verification type. |
| `CodeFrameworkDslEmitGeneratedFiles` | Defaults to true. Set false to skip inspection copies. Explicit `EmitCompilerGeneratedFiles` takes precedence. |
| `CompilerGeneratedFilesOutputPath` | Overrides the SDK location. Use a separate intermediate directory per project, configuration and framework. |

Roslyn writes copies for **all** generators when emission is enabled. This adds disk I/O. Keep custom output outside source globs, especially for other generators. The package tracks contract paths and removes obsolete DSL copies in the active directory when the set changes. Clean up previous custom directories if you relocate output.

## Build diagnostics

| Code | What to check |
| --- | --- |
| CODEDSL001 | The SDK is too old. Install a compatible SDK and check the selection in `global.json`. |
| CODEDSL002 | The detected Roslyn compiler is too old. Update the compiler toolset or remove a stale `CscToolPath` override. |
| CODEDSL003 | The generator or verification file is missing, or the generator assembly is damaged. Restore a fresh copy of the affected DSL package version. |
| CODEDSL004 | The bundled Markdig assembly is missing or damaged. Restore the DSL package itself. No application reference to Markdig is needed. |
| CODEDSL005 | Restore both analyzer entries. Check `IncludeAssets`, `ExcludeAssets` and custom `Analyzer` removals. |
| CODEDSL006 | Enable compiler execution. A C# error naming `CODEDSL006_GeneratorDidNotRun_CheckCompilerWarningsAndRestoreDslPackage` means the current compilation did not produce the internal marker. Check CS8032, CS8784, CS8785 and CS9057, restore the package and rebuild. |
| CODEDSL007 | A selected contract disappeared from `AdditionalFiles`. Restore it or use `CodeContractFileExcludes` or `EnableDefaultCodeContractItems=false` for intentional exclusions. |

Validation runs during real C# compilation with contract inputs. It checks packaged assembly hashes and registration independently of Roslyn. The compiler checks the marker in memory even with disk output off. Ordinary analyzer switches can leave generators active. No marker is required for an empty project. NuGet must restore and import the package before its checks can run. Missing imports, arbitrary compiler wrappers, deliberately excluded inputs, builds skipped by the IDE and failures before compilation may only have native diagnostics.
