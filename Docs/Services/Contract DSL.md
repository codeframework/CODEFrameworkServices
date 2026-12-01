# Contract DSL reference

A `.codecontract` file can declare one service interface and any number of data classes. The Roslyn generator emits them into the contracts assembly at compile time. Service implementations and handwritten message classes can still live in ordinary C# projects. The generated interface works with the same hosts and typed clients as a handwritten interface.

## Enable the generator

In the contracts project, reference the Contracts library and add the generator as an analyzer. Adjust these paths to your checkout. The sample uses .NET Standard 2.0 and a recent C# compiler with support for file-scoped namespaces.

```xml
<ItemGroup>
  <ProjectReference Include="../CODE.Framework.Services.Contracts/CODE.Framework.Services.Contracts.csproj" />
  <ProjectReference Include="../CODE.Framework.Services.Dsl/CODE.Framework.Services.Dsl.csproj"
                    OutputItemType="Analyzer"
                    ReferenceOutputAssembly="false" />
  <AdditionalFiles Include="*.codecontract" />
</ItemGroup>
```

Use `**/*.codecontract` if declarations live in subfolders. The generator project is currently marked non-packable. Reference it at build time from the checkout. Clients and hosts reference your compiled contracts library.

## File structure and operation signatures

Place the optional `namespace MyCompany.Contracts` first, without a semicolon. If omitted, the generator uses the project's `RootNamespace` when available, otherwise the global namespace. Write `contract` followed by an interface name. The operation list can be enclosed in a pair of braces. Every operation ends in a semicolon. Outside documentation values and quoted strings, `--`, `\\`, and `//` start a comment that runs to the end of the line.

```codecontract
namespace MyCompany.Contracts

contract ICatalogService
{
    -- Catalog operations
    GetItem;
    async FindItem(FindItemRequest);
    ItemResponse GetBySku(GetItemRequest);
    sync ItemResponse GetCachedItem(GetItemRequest);
    [Get] >Ping(); -- Synchronous health check.
}
```

| Declaration | Generated C# signature |
| --- | --- |
| `GetItem;` or `GetItem();` | `Task<GetItemResponse> GetItem(GetItemRequest request);` |
| `async FindItem(FindItemRequest);` | `Task<FindItemResponse> FindItem(FindItemRequest request);` |
| `ItemResponse GetBySku(GetItemRequest);` | `Task<ItemResponse> GetBySku(GetItemRequest request);` |
| `sync ItemResponse GetCachedItem(GetItemRequest);` | `ItemResponse GetCachedItem(GetItemRequest request);` |
| `[Get] >Ping();` | `PingResponse Ping(PingRequest request);` |

An omitted response or request type defaults to the operation name plus `Response` or `Request`. You can omit empty parentheses, including in a declaration with an explicit response type such as `ItemResponse GetItem;`. Both forms generate one request parameter. Put an explicit request type in parentheses. A declaration accepts one optional modifier. The default and `async` produce `Task<TResponse>`. Both `sync` and `>` produce a direct response. Operation names are emitted exactly as written.

Message type names may be simple identifiers or dot-qualified names that resolve in C#. The grammar accepts message names and one request type per operation. Use named message classes for collections, nullable fields, and other complex payloads. Handwritten C# contracts are available when you need a signature outside the DSL grammar.

## REST verbs and C# attributes

Use `[Get]`, `[Put]`, or another REST shortcut on an operation to select its verb explicitly. You can also use a full C# attribute to set the verb, route name, or authorization metadata.

```codecontract
[Rest(Method = RestMethods.Get, Name = "item")]
GetItem();

[Post]
SearchCatalog();
```

Without an explicit REST attribute or shortcut, the generator chooses the longest matching verb prefix, ignoring case. For example, `GetItem` maps to GET, `PostOrPutItem` maps to POST or PUT, and `SearchCatalog` maps to SEARCH. A name with no matching prefix maps to POST. Use explicit verbs for names such as `SearchCatalog` when your intended endpoint uses POST.

The recognized shortcuts and prefixes are `Post`, `Get`, `Put`, `Delete`, `Head`, `Trace`, `Search`, `Connect`, `PropFind`, `PropPatch`, `Patch`, `Mkcol`, `Copy`, `Move`, `Lock`, `Unlock`, `Options`, and `PostOrPut`. This list describes generated metadata. Verify the chosen verb with the host, client, and any intermediaries that will serve it.

Put ordinary C# attribute lists after the documentation keys and before the declaration. Common examples include `[StandardExceptionHandling]`, `[Obsolete]`, and `[AiTool(Title = "Look up item")]` on supported targets. The generator supplies `[ServiceContract]` and `[OperationContract]` unless already present. It imports the framework Contracts namespace and `System.ServiceModel`. Qualify other attribute and enum names when required. Put URL parameter attributes on request properties in DSL or C#.

## Documentation metadata

Place documentation directly above the interface or operation it describes, before any attributes. Use `summary` for a short label, `description` for usage detail, and `externalDocumentation` for a related URL. The nested `url` is required and the nested `description` is optional.

```codecontract
summary: Retrieves a catalog item.
description: |
  Use the item's **SKU** as the lookup key.
  The response contains its display name and lookup status.
externalDocumentation:
  description: Catalog integration guide
  url: https://example.com/catalog
[Get]
GetItem();
```

Values can appear on the key line or in an indented block. Comment markers in either form are part of the documentation text. Use `|` when indented text starts with a documentation key and a colon. Align keys at the same level, indent continuation lines consistently, and avoid duplicate keys. The generator keeps Markdown text in escaped XML documentation and emits plain-text documentation attributes for runtime discovery. Explicit `Summary`, `Description`, or `ExternalDocumentation` attributes take precedence over generated attributes of the same kind. Enable `GenerateDocumentationFile` if you want the compiler to write the XML documentation file.

## Declare data classes

Use `data Name { ... }` for a public class with read/write properties. A file can contain only data declarations, or it can place them before or after a service contract with braces. A brace-free service contract runs to the end of the file, so place any data declarations before it. All declarations share the file namespace, which defaults to the project's root namespace.

```codecontract
description: Selects and pages matching survey templates.
data GetSurveyTemplatesRequest
{
    description: The number of matching records to skip.
    int Offset = 0;

    description: The maximum number of matching records to return.
    int PageSize = 50;

    description: Matches part of the template name. An empty string matches all names.
    [DataMember(IsRequired = false)]
    string Search = "";

    description: Limits results to one lifecycle status when specified.
    [DataMember(IsRequired = false)]
    SurveyStatus Status = SurveyStatus.Unspecified;
}

description: Reports the outcome of the survey template lookup.
data GetSurveyTemplatesResponse : BaseServiceResponse { }
```

Write each property as `Type Name;` or `Type Name = expression;`. Use C# syntax for types, initializers, and an optional base class after `:`. The generator adds `[DataContract]` and `[DataMember(IsRequired = true)]` unless the declaration provides those attributes explicitly. Use `[DataMember(IsRequired = false)]` for a member that older messages may omit. Initializers set values on normal construction. The deserializer determines how omitted members are populated.

## Highlight contract examples on the web

Register `CODE.Framework.Services.Dsl/Editor/HighlightJs/codecontract.js` from the Services repository with highlight.js 11 to style `codecontract` code blocks. It recognizes operation declarations, REST shortcuts, C# attributes, comments, and inline Markdown in documentation values.

On a web page that already loads highlight.js and a theme, serve `codecontract.js` and load it after highlight.js. The script registers the language before `highlightAll()` runs.

```html
<pre><code class="language-codecontract">contract ISurveyService
[Get] &gt;Ping;
GetSurveyTemplates;</code></pre>

<script src="/js/codecontract.js"></script>
<script>hljs.highlightAll();</script>
```

For server-side rendering, load `highlight.js/lib/core` and pass the module exported by `codecontract.js` to `hljs.registerLanguage("codecontract", codeContract)`. Use `codecontract` as the fence language in Markdown renderers configured to use that highlight.js instance.

## Inspect output and diagnose build errors

```powershell
dotnet build Sample.Contracts -p:EmitCompilerGeneratedFiles=true
```

Look under the project's `obj` directory for `Contract.*.g.cs`. Keep generated files in intermediate output and edit the DSL source. `CODESVC001` identifies an invalid or unreadable declaration file. Check the diagnostic's line for missing punctuation, mismatched braces, unsupported signature syntax, or malformed documentation. Ordinary C# diagnostics can still come from the generated interface. For an unresolved type, check the message class, namespace, and project references. If the interface is missing entirely, check the analyzer reference and the `AdditionalFiles` glob.

Editor highlighting is optional. The repository includes a TextMate grammar and a Windows installation script under `CODE.Framework.Services.Dsl/Editor`. Building the project works with the CLI and standard IDE configuration.
