# Contract DSL reference

A `.codecontract` file can declare one service interface and any number of data classes and enums. The Roslyn generator emits them into the contracts assembly at compile time. Service implementations and handwritten message classes can still live in ordinary C# projects. The generated interface works with the same hosts and typed clients as a handwritten interface.

## Enable the generator

Use the .NET 10 SDK or later for this walkthrough. The package supports SDK 9.0.300 or newer with Roslyn 4.14 or newer. Add the packages to the C# class library that will contain your shared contracts. To try the generator in a new library, run the following commands.

```powershell
dotnet new classlib -n Catalog.Contracts -f net10.0
cd Catalog.Contracts
dotnet add package CODE.Framework.Services.Contracts
dotnet add package CODE.Framework.Services.Dsl
```

In Visual Studio, you can install the same packages using **Manage NuGet Packages** on the contracts project. If the project already references `CODE.Framework.Services.Contracts`, add only the DSL package. Use matching release versions.

In the project file, add `PrivateAssets="all"` to the DSL reference so that the generator stays in the project that owns the `.codecontract` files. Leave the Contracts reference available to projects that consume the compiled library. The resulting references look like this with your actual versions in place of `VERSION`.

```xml
<ItemGroup>
  <PackageReference Include="CODE.Framework.Services.Contracts" Version="VERSION" />
  <PackageReference Include="CODE.Framework.Services.Dsl" Version="VERSION" PrivateAssets="all" />
</ItemGroup>
```

Create `ICatalogService.codecontract` next to the project file.

```codecontract
contract ICatalogService

description: Looks up a catalog item by SKU.
GetItem;

data GetItemRequest
    Sku;

data GetItemResponse : BaseServiceResponse
    DisplayName;
```

Run `dotnet build`. The project now contains the generated `Catalog.Contracts.ICatalogService`, `GetItemRequest`, and `GetItemResponse`. The interface exposes `Task<GetItemResponse> GetItem(GetItemRequest request)`. Reference the compiled contracts project or package from your service implementation and callers. See the [service quickstart](Quickstart.md) for an implementation, REST hosting, and a typed client call.

NuGet registers the generator with Roslyn. The package picks up `.codecontract` files under the project directory automatically, respecting the SDK's default exclusions. The library can also target .NET Standard 2.0 with a recent C# language version. Use C# 12 or later for generated collection expressions. Follow the optional [editor setup](#highlight-and-complete-contracts-in-an-editor) for coloring and snippets. Builds use the same package setup in the IDE and on the command line.

Set `CodeContractFileExcludes` to a semicolon-separated list of paths or patterns to skip during discovery. To manage the file list yourself, set `EnableDefaultCodeContractItems` to `false` and list the files as `AdditionalFiles`. Files already listed as `AdditionalFiles` are included once.

When building the framework from a checkout, you can use project references instead, as `Sample.Contracts` does.

```xml
<ItemGroup>
  <ProjectReference Include="../CODE.Framework.Services.Contracts/CODE.Framework.Services.Contracts.csproj" />
  <ProjectReference Include="../CODE.Framework.Services.Dsl/CODE.Framework.Services.Dsl.csproj"
                    OutputItemType="Analyzer"
                    ReferenceOutputAssembly="false" />
  <AdditionalFiles Include="*.codecontract" />
</ItemGroup>
```

Use `**/*.codecontract` in the checkout example if declarations live in subfolders. The packaged build handles recursive discovery automatically.

## File structure and operation signatures

Place the optional `namespace MyCompany.Contracts` before the first declaration, without a semicolon. If omitted, the generator uses the project's `RootNamespace` when available, otherwise the global namespace. Write `contract` followed by an interface name. The operation list can be enclosed in a pair of braces. Every operation ends in a semicolon. Outside documentation values and quoted strings, `--`, `\\`, and `//` start a comment that runs to the end of the line. C# block comments use `/* ... */`.

Without braces, the operation list ends at the next `data` or `enum` declaration or at the end of the file.

REST verb keywords and inferred verb prefixes are case-insensitive. Other DSL keywords and documentation keys are case-sensitive.

```codecontract
namespace MyCompany.Contracts

contract ICatalogService
{
    -- Catalog operations
    GetItem;
    async FindItem(FindItemRequest);
    ItemResponse GetBySku(GetItemRequest);
    sync ItemResponse GetCachedItem(GetItemRequest);
    get >Ping(); -- Synchronous health check.
}
```

| Declaration | Generated C# signature |
| --- | --- |
| `GetItem;` or `GetItem();` | `Task<GetItemResponse> GetItem(GetItemRequest request);` |
| `async FindItem(FindItemRequest);` | `Task<FindItemResponse> FindItem(FindItemRequest request);` |
| `ItemResponse GetBySku(GetItemRequest);` | `Task<ItemResponse> GetBySku(GetItemRequest request);` |
| `sync ItemResponse GetCachedItem(GetItemRequest);` | `ItemResponse GetCachedItem(GetItemRequest request);` |
| `get >Ping();` | `PingResponse Ping(PingRequest request);` |

An omitted response or request type defaults to the operation name plus `Response` or `Request`. You can omit empty parentheses, including in a declaration with an explicit response type such as `ItemResponse GetItem;`. Both forms generate one request parameter. Put an explicit request type in parentheses. A declaration accepts one optional modifier. The default and `async` produce `Task<TResponse>`. Both `sync` and `>` produce a direct response. Operation names are emitted exactly as written.

Message type names may be simple identifiers or dot-qualified names that resolve in C#. Each operation has one request and one response type. Reference either type by name or declare it inline. Handwritten C# contracts are available when you need a signature outside the DSL grammar.

### Declare a request inline

Write the request properties inside braces in the operation's parentheses. The generator emits a public data class in the contract namespace, named after the operation plus `Request` by default. The operation still takes one request object. Separate properties with commas or semicolons. The separator after the last property is optional.

```codecontract
description: Loads a survey revision.
GetSurvey({ inline id SurveyId, optional id VersionId });
```

This generates the same request type and operation signature as `GetSurvey;` with a separate `data GetSurveyRequest` declaration containing those properties. Property types, initializers, attributes, documentation, and URL bindings work the same way in either form. Add the class name before the opening brace to choose a different name.

```codecontract
description: Loads a specific survey revision.
GetSurvey(
    description: Identifies the survey and revision to load.
    SurveySelection {
        description: The identifier of the survey.
        inline id SurveyId,

        description: An empty GUID selects the latest revision.
        optional id VersionId
    });
```

Class-level documentation and C# attributes go after the opening parenthesis and before the class name or opening brace. Add a base type after the body, as in `SurveySelection { ... } : BaseRequest`, or before it, as in `SurveySelection : BaseRequest { ... }`. Specify the base type once. Declare a generated request type once in the namespace. Other operations can reference it by name. The `operation-inline-request` editor snippet inserts an inline request.

### Declare a response inline

Put the response body before the operation name. An unnamed response uses the operation name plus `Response`. The same property syntax, defaults, and metadata rules apply as for an inline request. By default the operation returns `Task<TResponse>`. Use `sync` or `>` for a direct return value.

```codecontract
description: Looks up a customer by ID.
{ id Id, FirstName, LastName } GetCustomer({ inline id Id });
```

This generates `GetCustomerResponse` and `GetCustomerRequest`. Put an explicit class name before the properties if needed. Inline requests and responses both accept `: BaseType` after their closing brace, or before their opening brace.

```codecontract
description: Looks up a customer using the shared request and response base classes.
{ id Id, FirstName, LastName } : BaseServiceResponse GetCustomer({ inline id Id } : BaseServiceRequest);
```

To attach documentation or attributes to the response class itself, enclose its declaration in parentheses. Place the class metadata inside the parentheses and keep operation metadata above the operation.

```codecontract
description: Loads the customer profile.
(
    description: Represents a customer profile.
    [DataContract(Name = "customer")]
    CustomerDetails : BaseServiceResponse {
        description: The name shown in the customer list.
        DisplayName
    }
) GetCustomer({ inline id Id });
```

The `operation-inline-response` editor snippet inserts an inline response and request. Use `operation-inline-inherited` to include base classes on both messages.

## Import namespaces and types

Use C# `using` directives to import a namespace, define an alias, or import static members. Keep their terminating semicolons. Place them before the first declaration. Directives before `namespace` go at file scope. Directives after it go inside that namespace in the generated C#. Each directive applies to its own `.codecontract` file. Project-wide imports can still be declared with `global using` in C#.

The generator imports `System` at file scope, so types such as `DateTime` are available by default. An explicit file-scope import of `System` is emitted once.

```codecontract
using System;
using Date = System.DateTime;
using static System.DateTime;

namespace Example.Contracts

data AuditInformation
{
    Date CreatedUtc = MinValue;
    DateTime? UpdatedUtc = null;
}
```

Imports and aliases can also refer to DSL types elsewhere in the project. Put the relevant import in the `.codecontract` file when you want the generator to infer an object default or qualify a bare enum member for a type in another namespace.

## REST verbs and C# attributes

The generator matches the longest REST verb prefix in the operation's name, ignoring case. It uses the prefix for the HTTP method and the remaining text for the exposed REST name. The C# operation name and signature stay the same. For example, `GetCustomers();` exposes GET at `Customers`, and `PostOrPutItem();` exposes POST or PUT at `Item`. With no matching prefix, the default is POST and the REST name falls back to the C# method name. A name that consists entirely of a verb, such as `Get`, keeps that full name.

As a special case, the case-insensitive `Save` prefix defaults to `PostOrPut` and is trimmed from the exposed REST name.

```codecontract
description: Saves a customer's details.
SaveCustomer;
```

This exposes POST and PUT at `Customer`. An operation named exactly `Save` keeps that name. Use an explicit verb keyword such as `put` or `[Rest(Method = ...)]` to choose a different method, and `[Rest(Name = ...)]` to override the exposed name.

The ASP.NET Core host registers `PostOrPut` as two HTTP methods on the same URL. Both invoke the same operation with the same parameter binding and authorization. OpenAPI lists a POST and a PUT operation under that path. Typed REST clients send POST by default. Use the `postorput` keyword or `[Rest(Method = RestMethods.PostOrPut)]` to select this behavior explicitly.

Use a case-insensitive verb keyword such as `get` or `put` before the operation signature to select the HTTP method explicitly. Place it before or after the execution modifier, as in `get >Ping();` or `sync GET Ping();`. Use one verb keyword per operation. A name used on its own, as in `get();`, still declares an operation. Escape an unqualified response type that shares a verb name, as in `@Get`.

Use `[Rest(...)]` to set the method, name, route, or authorization metadata. The generator fills in omitted `Method` and `Name` values on the same attribute. An explicit `Method` takes precedence over a verb keyword. Brackets are reserved for ordinary C# attributes, which can appear before the verb. A bracketed identifier such as `[Get]` resolves as a C# attribute.

```codecontract
[Rest(Name = "ListAllCustomers")]
GetCustomers();

post SearchCatalog();
```

This exposes GET at `ListAllCustomers` and POST at `Catalog`. For a published endpoint that used the full C# method name, write `[Rest(Name = null)]` to retain that name. Use `Name = ""` for the service root. A non-null `Route` still defines the route used by the ASP.NET Core host.

The recognized verb keywords and prefixes are `post`, `get`, `put`, `delete`, `head`, `trace`, `search`, `connect`, `propfind`, `proppatch`, `patch`, `mkcol`, `copy`, `move`, `lock`, `unlock`, `options`, and `postorput`. This list describes generated metadata. Verify the chosen verb with the host, client, and any intermediaries that will serve it.

Put ordinary C# attribute lists after the documentation keys and before the declaration. Common examples include `[StandardExceptionHandling]`, `[Obsolete]`, and `[AiTool(Title = "Look up item")]` on supported targets. The generator supplies `[ServiceContract]` and `[OperationContract]` unless already present. It imports the framework Contracts namespace and `System.ServiceModel`. Qualify other attribute and enum names when required. Put URL parameter attributes on request properties in DSL or C#.

## Documentation metadata

Start each documentation key on its own line above the declaration it describes, before any attributes. Use `summary` for a short label, `description` for usage detail, and `externalDocumentation` for a related URL. Write `externalDocumentation:` on its own line and indent its entries. The nested `url` is required and the nested `description` is optional.

```codecontract
summary: Retrieves a catalog item.
description: |
  Use the item's **SKU** as the lookup key.
  The response contains its display name and lookup status.
externalDocumentation:
  description: Catalog integration guide
  url: https://example.com/catalog
GetItem();
```

Values can appear on the key line or in an indented block. The pipe is optional for ordinary continuation lines. Use `|` when indented text starts with a documentation key and a colon. Comment markers in either form are part of the documentation text. Outside documentation and quoted strings, lines starting with `---` are ordinary comments that can serve as visual separators without pairing. Declarations can be flush left or indented. Align documentation keys at the same level, indent their continuation lines, and avoid duplicate keys.

The generator keeps Markdown text in escaped XML documentation and emits plain-text documentation attributes for runtime discovery. Explicit `Summary`, `Description`, or `ExternalDocumentation` attributes take precedence over generated attributes of the same kind. Enable `GenerateDocumentationFile` if you want the compiler to write the XML documentation file.

## Declare data classes

Use `data Name` for a public class with read/write properties. Braces are optional. Without braces, the property list ends at the next `data`, `enum`, or `contract` declaration or at the end of the file. Documentation and attributes before a declaration apply to that declaration. All declarations share the file namespace, which defaults to the project's root namespace.

```codecontract
description: Selects and pages matching survey templates.
data GetSurveyTemplatesRequest

description: The number of matching records to skip.
int Offset;

description: The maximum number of matching records to return.
required int PageSize = 50;

description: Matches part of the template name. An empty string matches all names.
optional Search;

description: Limits results to one lifecycle status when specified.
optional SurveyStatus Status = SurveyStatus.Unspecified;

description: Reports the outcome of the survey template lookup.
data GetSurveyTemplatesResponse : BaseServiceResponse { }
```

Write a property as `Name;` or `Name = expression;` to use the default type, `string`. Put an explicit C# type before the name for other types, as in `int Offset = 0;`. Data property types support C# forms such as generic types, nullable types, and qualified names including `global::`. Use C# expressions for initializers and a C# type for an optional base class after `:`. End every property with a semicolon. The generator adds `[DataContract]` to the class and `[DataMember]` with the appropriate `IsRequired` setting to each property unless you supply those attributes explicitly.

Without an initializer, a property whose type is another `data` class in the project gets a fresh instance. The referenced class can appear later in the file or in another `.codecontract` file. Use a `using` directive or a qualified name for a type in another namespace. A property annotated with `?` starts at `null`. You can also specify `= null` explicitly.

```codecontract
data CustomerInformation
{
    AddressInformation Address;
    optional AddressInformation? BillingAddress;
}

data AddressInformation
{
    Street;
    Street2;
}
```

For recursive data classes, break each construction cycle with a property initialized to `null`, either by annotating it with `?` or by specifying `= null`. The compiler reports `CODESVC002` on an implicit default that would create a construction cycle.

Use `T[]` on a data property to generate a `List<T>`. Each object gets its own empty list by default. Use `T[]?` or `= null` to start without a list, or provide a C# collection expression to seed it. An element annotation such as `string?[]` allows null elements and still starts with an empty list. Repeating the brackets, as in `T[][]`, produces a list of lists. Ranked types such as `T[,]` retain their C# array type.

The binary type `byte[]` (also spelled `System.Byte[]` or `global::System.Byte[]`) generates a C# byte array and defaults to an empty array. Use `byte[]?` or `= null` for a null default. Each byte buffer in `byte[][]` remains an array, so the generated type is `List<byte[]>`. The shorthand works in standalone and inline data, and the `property-byte-array` editor snippet inserts it.

```codecontract
description: Contains the uploaded file content.
data UploadContent
{
    description: The bytes supplied by the caller.
    byte[] Bytes;
}
```

```codecontract
data CustomerResponse : BaseServiceResponse
{
    CustomerInformation[] Customers;
    optional CustomerInformation[]? ArchivedCustomers;
}
```

With no explicit initializer, an inferred or declared `string` starts at `string.Empty`, a GUID starts at `Guid.Empty`, and numeric properties start at zero of their declared type. A property annotated with `?` starts at `null`. This applies to strings, GUIDs, numeric types, and reference types such as lists and nested data classes.

An explicit initializer takes precedence. Use `''` as the entire initializer to request an empty string or GUID, including for nullable properties such as `Guid? CustomerId = '';`. Use `= null` when you want to specify a null initializer directly.

Use `Guid`, `guid`, `uid`, or `id` as the property type for a `System.Guid`. The aliases work in nullable and collection types too, as in `id? CustomerId = null;` and `uid[] CustomerIds = [];`. Escape or qualify a user-defined type with the same name, as in `@id` or `MyNamespace.id`.

Use `bool`, `boolean`, or `bit` for a Boolean property and `DateTime` or `datetime` for a date and time property. The aliases also work in nullable and collection types. For example, `boolean Enabled;` generates a `bool`, `bit[] Flags;` generates a `List<bool>`, and `optional datetime? EndsAt = null;` generates a nullable `DateTime`. Escape or qualify a custom type whose name matches an alias, as in `@bit` or `MyNamespace.datetime`.

Properties are required by default. Write `required` to make that explicit, or prefix a property with `optional` to allow older messages to omit it. These modifiers control serialized member presence. For custom serialization metadata such as a wire name, write an explicit `[DataMember(...)]` in place of the modifier.

Use `vMAJOR.MINOR.PATCH` to record when a property was introduced.

```codecontract
description: Identifies the survey revision to load.
data GetSurveyRequest
{
    description: Identifies the survey to load.
    inline id SurveyId;

    description: Selects the revision. An empty ID selects the latest revision.
    v1.0.1 id VersionId;
}
```

The version modifier makes the property optional for serialization and preserves its declared type and default. It works in standalone data classes, inline requests, and inline responses. It can be combined with `named` in either order. Since REST path segments are required, `inline` cannot be combined with a version. A version also takes the place of `required`, `optional`, or an explicit `[DataMember(...)]`.

The property carries `[AddedInVersion("1.0.1")]` in the assembly. Swagger UI shows “Added in v1.0.1.” alongside the property's description in the schema or query parameter. The generator also adds the note to the C# XML summary for IntelliSense. Enable `<GenerateDocumentationFile>true</GenerateDocumentationFile>` in the contract project and distribute the matching XML file alongside the DLL, including when you ship the contract in a NuGet package. The accompanying editor snippet is `property-versioned`.

Initializers set values on normal construction. A reference property can start at `null`, and the generator preserves its declared type. Add `?` explicitly to tell C# nullable reference analysis that a reference can be null. Use a nullable value type, such as `int?`, to store null in a value property. The deserializer determines how omitted members are populated.

Use `min`, `max`, `MinValue`, or `MaxValue` as the whole initializer to select a standard type's lower or upper bound. These spellings are case-insensitive. They work with bounded numeric and date and time types, as well as `char`, using the usual C# type names, qualified framework names, or the DSL `datetime` alias. On a nullable property the bound comes from the underlying type. You can still write an explicit initializer such as `DateTime.MaxValue`.

For `datetime` and `DateTime` properties, including nullable ones, use `now` for the local date and time, `utcnow` for the UTC date and time, or `today` for midnight on the current local date. These whole-initializer shortcuts are case-insensitive. They generate `DateTime.Now`, `DateTime.UtcNow`, and `DateTime.Today`, respectively, and are evaluated when a new message object is constructed. Qualified C# expressions such as `DateTime.Now` still work.

```codecontract
description: Defines the start, end, and lower limit for a schedule.
data ScheduleLimits
{
    description: The earliest supported start date.
    datetime StartDate = min;

    description: The latest supported end date.
    datetime EndDate = MaxValue;

    description: The smallest supported decimal amount.
    decimal Amount = minvalue;

    description: The local calendar date for this schedule, starting at midnight.
    datetime ScheduleDate = today;

    description: The UTC timestamp assigned when the message is created.
    datetime CreatedAt = utcnow;
}
```

If a C# type is named `optional`, `required`, `named`, or `inline`, prefix its name with `@` when using it as an unqualified property type.

### Bind request properties to the URL

Use `named` for a query parameter and `inline` for a path segment. Each emits a `RestUrlParameter` attribute. Combine `named` with `optional` or `required` in either order. Inline parameters are required, so combining `inline` with `optional` in either order reports `CODESVC001`. You can combine `inline` with explicit `required` in either order. Unmarked properties use the host's default binding, which allows named query parameters on GET operations. Use explicit `named` when you want URL metadata, including for an operation that also accepts a request body.

```codecontract
description: Selects and pages matching surveys.
data GetSurveysRequest
{
    description: Matches part of a survey name.
    inline Search;

    description: Selects the lifecycle state.
    inline(1) SurveyStatus Status = Unspecified;

    description: Skips the specified number of results.
    named optional int Offset;
}

description: Identifies the survey lifecycle state.
enum SurveyStatus { Unspecified, Draft, Published }
```

Inline positions within a declaration must be unique and contiguous, starting at zero. Write `inline` or `inline(0)` for the first segment and give every later segment an explicit position. The positions determine the URL order regardless of the order of the properties. Duplicate positions, a missing zero, or gaps are reported as `CODESVC001`.

In this example, the host appends the required segments `/{Search}/{Status}` to the operation route and reads `Offset` from a query string such as `?Offset=20`.

You can still write `[RestUrlParameter(...)]` directly. Use one form per property. When a declaration mixes shorthand and attributes, the generator includes inline attributes with a directly specified mode and a literal position (or the default position of zero). If it encounters a computed attribute value, it can still report duplicate known positions but leaves the gap check to declarations with fully known positions.

## Declare enums

Use C# enum syntax and omit the access modifier. The generator emits a public enum in the file namespace. The body uses braces and comma-separated members. A trailing comma and a semicolon after the closing brace are both optional. C# underlying types, explicit values, attributes, and XML documentation comments work as written. Serialization attributes are emitted only when you write them.

Put the usual front matter directly above an enum member and before any C# attributes. Members support `description:`, `summary:`, and `externalDocumentation:`, including indented multiline values and Markdown. The generator emits XML documentation and plain-text documentation attributes on the generated enum field. An explicit C# attribute of the same kind takes precedence. The editor snippet is `enum-member-documented`.

```codecontract
enum ProductNameRoles
{
    description: Can view product details.
    ReadOnly,

    description: Can fully edit the product.
    ReadWrite
}
```

```codecontract
enum SurveyStatus
{
    Unspecified,
    Draft,
    Published,
    Closed,
    Archived
}

data SurveySummaryInformation
SurveyStatus Status = Unspecified;
```

In a data property initializer, a single member name, optionally in parentheses, can stand in for its qualified value when the property's type is an enum declared in the DSL. The enum can appear before or after the property, or in another `.codecontract` file in the same project. The generator turns `Unspecified` into `SurveyStatus.Unspecified` when that member exists. It preserves C# escapes on member names such as `@event`. You can also write the qualified form directly. Use it for external enums or when combining flag values.

Keep existing member values stable when an enum is already used on the wire. Apply the same C# rules for flags and explicit numeric values.

## Compiler diagnostic locations

When the build supplies a project directory and an absolute contract path, the generator emits C# `#line` directives for interface, operation, named data class and property declarations. For example, if `MissingType` is unknown, CS0246 points to line 3 of this contract.

```codecontract
data Order
{
    MissingType Customer;
}
```

The column still refers to generated C#. Enum bodies, attributes and other unmapped regions keep their generated locations. CODESVC001 and CODESVC002 already carry DSL spans and do not depend on these directives.

Generated source contains the absolute DSL path when mapping is active. Line directives can affect caller file and line information in initializer expressions. To retain the previous behavior, set the following property in the project using the generator package.

```xml
<PropertyGroup>
  <MapCodeContractDiagnostics>false</MapCodeContractDiagnostics>
</PropertyGroup>
```

## Highlight and complete contracts in an editor

From the repository root on Windows, run the editor installer and reopen the editor. Pass `-Editor VisualStudio` or `-Editor VSCode` to install for just one editor.

```powershell
./CODE.Framework.Services.Dsl/Editor/Install-CodeContractHighlighting.ps1
```

Visual Studio and VS Code include support for TextMate grammars. The installer adds the `.codecontract` grammar and snippets to both editors, plus a theme mapping for Visual Studio. In VS Code it registers the files through a syntax-and-snippets package. This setup uses the editors' built-in support and needs no separate TextMate installation or runtime. CLI builds work independently of the editor setup.

In a `.codecontract` file, use the editor's completion list (`Ctrl+Space` with standard shortcuts) for snippets such as `using`, `using-alias`, `using-static`, `data`, `enum`, `property`, `property-typed`, `property-data`, `property-list`, `property-guid`, `property-bool`, `property-datetime`, `property-datetime-current`, `property-bound`, `property-enum`, `optional`, `required`, and `response`. Use `verb` to insert an explicit REST verb, and `property-url-named` or `property-url-inline` for REST URL properties. These completions insert DSL syntax with editable placeholders.

With the syntax-only installer, enter enum member names manually in `.codecontract` files. The [editor extensions](Editor.md) also offer enum values after `=` or `SurveyStatus.` when the DSL declaration is available. Normal C# IntelliSense can list the members of the generated enum in a `.cs` file.

## Highlight contract examples on the web

Register `CODE.Framework.Services.Dsl/Editor/HighlightJs/codecontract.js` from the Services repository with highlight.js 11 to style `codecontract` code blocks. It recognizes imports, contracts and operations, REST verb keywords, C# attributes, data declarations and properties, enums and their members, comments, and Markdown in documentation values.

On a web page that already loads highlight.js and a theme, serve `codecontract.js` and load it after highlight.js. The script registers the language before `highlightAll()` runs.

```html
<pre><code class="language-codecontract">contract ISurveyService
get &gt;Ping;
GetSurveyTemplates;</code></pre>

<script src="/js/codecontract.js"></script>
<script>hljs.highlightAll();</script>
```

For server-side rendering, load `highlight.js/lib/core` and pass the module exported by `codecontract.js` to `hljs.registerLanguage("codecontract", codeContract)`. Use `codecontract` as the fence language in Markdown renderers configured to use that highlight.js instance.

## Inspect output and diagnose build errors

### Build after cloning

Run `dotnet --version` from the solution directory, then `dotnet restore` and `dotnet build`. A normal build also restores packages automatically. Use .NET SDK 9.0.300 or newer with Roslyn 4.14 or newer. The framework checkout and its tests require .NET 10 or later. The compiler runs on the build machine regardless of the contracts library's target. For .NET Standard projects the package defaults an unset language version to C# 12 for collection expressions. Check explicit `LangVersion` settings if you see language feature errors.

NuGet imports the package's MSBuild files and registers the generator and its private Markdig dependency as analyzer assets. No extension or global tool is required. Editor extensions provide optional highlighting and completion. If types are missing, start with the first restore or compiler error. Check `global.json`, feed access, the owning project's direct references, and the file list in `obj/<project>.csproj.<framework>.codecontract.inputs`. For a detailed trace, rebuild with `dotnet build -t:Rebuild -v:diag` and check the compiler's analyzer and additional file arguments.

### Generated code

Open `Contract.*.g.cs` under `obj/<configuration>/<framework>/generated/CODE.Framework.Services.Dsl/CODE.Framework.Services.Dsl.ContractGenerator/`. These inspection copies are disposable. Keep them out of Git and edit the contract. Use Go To Definition in a generator-aware IDE or inspect the copies to check generated names, initializers and metadata. For debugging generated C# locations, rebuild in Debug with `-p:MapCodeContractDiagnostics=false`. By default mapped diagnostics point to the declaration.

| MSBuild property | Behavior |
| --- | --- |
| `CodeFrameworkDslInstalled` | Reports that the package targets loaded. It does not prove generation ran. |
| `CodeFrameworkDslEnableValidation` | Defaults to true. Set false to bypass package checks and the internal verification type. |
| `CodeFrameworkDslEmitGeneratedFiles` | Defaults to true. Set false to skip inspection copies. Explicit `EmitCompilerGeneratedFiles` takes precedence. |
| `CompilerGeneratedFilesOutputPath` | Overrides the SDK location. Use a separate intermediate directory per project, configuration and framework. |

Roslyn writes copies for **all** generators when emission is enabled. This adds disk I/O. Keep custom output outside source globs, especially for other generators. The package tracks contract paths and removes obsolete DSL copies in the active directory when the set changes. Clean up previous custom directories if you relocate output.

### Build diagnostics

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

### Checkout sample

The sample uses a project reference and needs an explicit compiler switch for inspection copies.

```powershell
dotnet build Sample.Contracts -p:EmitCompilerGeneratedFiles=true
```

Look under the project's `obj` directory for `Contract.*.g.cs`. Keep generated files in intermediate output and edit the DSL source. `CODESVC001` identifies an invalid or unreadable declaration file. Check the diagnostic's line for missing punctuation, mismatched braces, unsupported signature syntax, or malformed documentation. Ordinary C# diagnostics can still come from the generated interface. For an unresolved type, check the message class, namespace, and project references. If the interface is missing entirely, check the analyzer reference and the `AdditionalFiles` glob.

Editor highlighting is optional. The repository includes a TextMate grammar and a Windows installation script under `CODE.Framework.Services.Dsl/Editor`. Building the project works with the CLI and standard IDE configuration.
