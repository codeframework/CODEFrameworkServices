# Samples and verification

Run the commands from the Services repository root with the .NET 10 SDK. The quickstart walks through adding a complete service. The existing sample programs let you try the framework without adding code.

## Build the contracts and inspect the DSL

```powershell
dotnet build Sample.Contracts -p:EmitCompilerGeneratedFiles=true
```

`Sample.Contracts/ISampleDslService.codecontract` illustrates shorthand, a synchronous ping, shared message types, Markdown descriptions, and inferred REST verbs and names. Its data classes show versioned and optional properties, a nested property with a fresh default instance, an unqualified enum default, and a `CustomerInformation[]` property that generates a list.

The companion `Sample.Services.Implementation/SampleDslService.cs` implements the contract with hardcoded demo data. `Sample.Web` hosts it alongside `CustomerService` and `UserService`. Use the [DSL quickstart](Quickstart.md) to add your own service.

## Try REST, OpenAPI, and API-key validation

```powershell
dotnet run --project Sample.Web --no-launch-profile --urls http://localhost:5008
```

With the host running, open `http://localhost:5008/swagger` in a browser. The raw OpenAPI document is at `/openapi.json`.

In Swagger UI, expand **SampleDslService** and try `GET /api/dsl/Customers`. Use a returned ID with `GET /api/dsl/Customer/{Id}`. `POST /api/dsl/Customer/{Id}` and `PUT /api/dsl/Customer/{Id}` both return a fixed demo customer ID. DELETE simulates removal of a known customer. The demo data stays fixed across calls, and the DSL routes are open for local testing.

To try API-key validation on the separate customer service, run the following in a second terminal.

```powershell
curl.exe -i http://localhost:5008/api/customers
curl.exe -i -H "X-Api-Key: sample-customer-api-key" http://localhost:5008/api/customers
dotnet run --project Sample.Client.Console
```

With the checked-in settings, the first request returns 401 and the second returns the customer response with HTTP 200. In Swagger UI, use **Authorize** with `sample-customer-api-key` for customer operations. The console sample supplies that demo key automatically and pauses between calls. The Razor Pages caller in `Sample.Client.Web` shows client configuration in an ASP.NET Core application. The sample host also exposes `/mcp`, where the customer lookup tool requires the demo key for execution.

The sample user service accepts `POST /api/users/authenticate` with `userName`, `password`, and optional `rememberMe` in the JSON body. Use dummy values with the local demo and HTTPS when sending real credentials.

```powershell
$body = @{ userName = 'demo@example.com'; password = 'demo-password'; rememberMe = $false } | ConvertTo-Json
Invoke-RestMethod -Method Post -Uri 'http://localhost:5008/api/users/authenticate' -ContentType 'application/json' -Body $body
```

## Try in-process execution

```powershell
dotnet run --project Sample.Client.ConsoleInProcess
```

The in-process console registers the implementations locally and pauses between synchronous examples before making an async call. It can run independently of `Sample.Web`.

## Run regression tests

```powershell
dotnet test CODE.Framework.Services.Tests/CODE.Framework.Services.Tests.csproj
```

If a configured private feed prevents restore, use the public feed for this project, then test without restoring again.

```powershell
dotnet restore CODE.Framework.Services.Tests/CODE.Framework.Services.Tests.csproj --source https://api.nuget.org/v3/index.json
dotnet test CODE.Framework.Services.Tests/CODE.Framework.Services.Tests.csproj --no-restore
```

The suite includes generator syntax, diagnostics, and metadata, real loopback HTTP routing and payload handling, failures and retries, asynchronous calls, in-process registration, proxy behavior, credential isolation, OpenAPI, and MCP tool validation. When adding a service or changing its contract, build the contracts project first. Then verify the endpoint with a representative request and the typed client, including variable URL values, an application failure, and any relevant authentication failure.
