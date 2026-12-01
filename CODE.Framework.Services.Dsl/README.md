# CODE Framework Services contract DSL

Use the .NET 10 SDK or later. Install this package and `CODE.Framework.Services.Contracts` in the C# class library that owns your service contracts. Keep the DSL package private so it stays in the project that generates the code.

```xml
<PackageReference Include="CODE.Framework.Services.Dsl" Version="VERSION" PrivateAssets="all" />
<PackageReference Include="CODE.Framework.Services.Contracts" Version="VERSION" />
```

Use matching release versions for both references. Add a `.codecontract` file to the project or a subdirectory and run `dotnet build`. NuGet registers the source generator and includes the contract files automatically.

Follow the [installation walkthrough and first build](https://docs.codeframework.io/Services/Contract-DSL#enable-the-generator) for a complete example. The same reference covers syntax, file discovery settings, and optional editor highlighting.
