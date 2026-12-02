# Build a service with the contract DSL

This tutorial adds a small catalog API to the Services solution's existing sample projects. It uses an async operation with a query parameter, then calls it over HTTP and through a typed .NET client. Start in the Services repository root with the .NET 10 SDK.

Working in your own solution? Start with the [NuGet setup and first build](Contract%20DSL.md#enable-the-generator), then use this tutorial as a guide to implementing, hosting, and calling your service.

## 1. Declare the contract

Create `Sample.Contracts/ICatalogService.codecontract`. The sample contracts project already includes `.codecontract` files in the project directory and its subdirectories, and references the generator.

For syntax coloring and snippets in Visual Studio or VS Code, follow the optional [editor setup](Contract%20DSL.md#highlight-and-complete-contracts-in-an-editor).

```codecontract
namespace Sample.Contracts

summary: Looks up catalog items.
contract ICatalogService

summary: Looks up an item by SKU.
description: Returns the display name for the requested SKU.
[Rest(Name = "item")]
GetItem;
```

The generator emits `Task<GetItemResponse> GetItem(GetItemRequest request)`. The `Get` prefix selects GET, and `Name = "item"` sets the REST name to `item`. The C# operation name stays `GetItem`.

## 2. Define the messages and implement the operation

Append these data declarations to `Sample.Contracts/ICatalogService.codecontract`, after the last operation. The first `data` declaration ends the contract.

```codecontract
description: Identifies the catalog item to look up.
data GetItemRequest

description: The catalog SKU to match exactly.
named Sku;

description: Returns the catalog item's display name.
data GetItemResponse : BaseServiceResponse

description: The display name when an item was found.
DisplayName;
```

Create `Sample.Services.Implementation/CatalogService.cs`.

```csharp
using System.Threading.Tasks;
using Sample.Contracts;

namespace Sample.Services.Implementation;

public sealed class CatalogService : ICatalogService
{
    public Task<GetItemResponse> GetItem(GetItemRequest request) =>
        Task.FromResult(request.Sku == "A-123"
            ? new GetItemResponse { DisplayName = "Desk lamp" }
            : new GetItemResponse { Success = false, FailureInformation = "Unknown SKU." });
}
```

This implementation uses an in-memory lookup. An implementation backed by a database or another API can return the task from that dependency or use `await` for asynchronous I/O.

## 3. Register and try the REST endpoint

Inside the existing `AddHostedServices` callback in `Sample.Web/Program.cs`, add the following after the existing service registrations. The sample already enables REST and OpenAPI middleware.

```csharp
config.Services.Add(new()
{
    ServiceType = typeof(CatalogService),
    RouteBasePath = "/api/catalog"
});
```

Run the host and call it from a second terminal.

```powershell
dotnet run --project Sample.Web --no-launch-profile --urls http://localhost:5008
```

```powershell
curl.exe -i "http://localhost:5008/api/catalog/item?Sku=A-123"
```

Expect HTTP 200 and a JSON response with `success: true` and `displayName: "Desk lamp"`. Use the request property spelling `Sku` in the URL. Substitute `unknown` for the SKU to see an application failure with `success: false`. Open `/openapi.json` to inspect the generated operation and `/swagger` to try it interactively.

## 4. Call the same operation from .NET

In `Sample.Client.Console/Program.cs`, try this snippet after the startup configuration. It supplies a service base URL explicitly. Import `Sample.Contracts` and `CODE.Framework.Services.Client` if needed.

```csharp
var item = await ServiceClient.CallAsync<ICatalogService, GetItemResponse>(
    service => service.GetItem(new GetItemRequest { Sku = "A-123" }),
    "http://localhost:5008/api/catalog");

Console.WriteLine(item.Success ? item.DisplayName : item.FailureInformation);
```

For normal application configuration, set `RestServiceUrl:ICatalogService` to the base URL and omit the URL argument. See [Call services from .NET](Clients.md) for configuration, in-process calls, and error handling. See the [DSL reference](Contract%20DSL.md) for additional declarations and metadata.
