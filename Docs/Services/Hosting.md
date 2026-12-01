# Host services in ASP.NET Core

Create a .NET 10 ASP.NET Core application with references to `CODE.Framework.Services.Server.AspNetCore` and the service implementation. The implementation references its shared contracts library. Both generated and handwritten contracts use the same registration.

## Register the implementation and middleware

The example hosts the `CatalogService` from the [DSL quickstart](Quickstart.md). If you are adding it to the existing sample, add its registration to the sample's existing callback.

```csharp
using CODE.Framework.Services.Server.AspNetCore;
using Sample.Services.Implementation;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddHostedServices(config =>
{
    config.Services.Add(new()
    {
        ServiceType = typeof(CatalogService),
        RouteBasePath = "/api/catalog"
    });
});

var app = builder.Build();

app.UseOpenApiHandler();
app.UseServiceHandler();
app.Run();
```

`AddHostedServices` binds the `ServiceHandler` configuration section before invoking its callback. Use the callback for explicit type references, validators, and lifecycle delegates. The host registers implementation types as transients and resolves them through the request's dependency injection scope. Register constructor dependencies in `builder.Services` before building the app. Prefer one service contract per hosted implementation so contract discovery is unambiguous.

For deployment-based registration, configure the assembly and fully qualified type name using `ServiceHandler:Services`. With this approach, invoke `AddHostedServices()` and keep the assembly available to the host. Use a distinct base path for each REST service.

```json
{
  "ServiceHandler": {
    "Services": [
      {
        "ServiceTypeName": "Sample.Services.Implementation.CatalogService",
        "AssemblyName": "Sample.Services.Implementation.dll",
        "RouteBasePath": "/api/catalog",
        "JsonFormatMode": "CamelCase"
      }
    ]
  }
}
```

## Routing, JSON, and CORS

The service base path and the operation's REST metadata determine the URL. For example, `Name = "item"` and `Method = RestMethods.Get` under `/api/catalog` give `GET /api/catalog/item`. The [contracts guide](Contracts.md#map-requests-to-http) describes body, query, and path binding.

The server defaults to `CamelCase` JSON property names. Select `ProperCase` to preserve declared property names. The host reads JSON property names case-insensitively. Check both input and output when updating a public service's JSON configuration.

`ServiceHandler:Cors` controls the framework's REST CORS policy. Configure `AllowedOrigins`, `AllowedMethods`, `AllowedHeaders`, and `AllowCredentials` for the browser clients you support. Supply comma-separated values and include the actual deployed methods and headers. For example, an API serving a browser on `https://portal.example.com` can use the following settings under `ServiceHandler`.

```json
{
  "Cors": {
    "UseCorsPolicy": true,
    "AllowedOrigins": "https://portal.example.com",
    "AllowedMethods": "GET,OPTIONS",
    "AllowedHeaders": "Content-Type,X-Api-Key",
    "AllowCredentials": false
  }
}
```

Set `UseCorsPolicy` to false if the application supplies its own CORS policy. See [API keys and MCP](API%20Keys%20and%20MCP.md) for API-key validation and MCP's separate host and origin settings.

## OpenAPI and Swagger UI

`UseOpenApiHandler()` serves the definition at `/openapi.json` by default. Pass an `OpenApiInfo` via the `info` argument to specify the title and other document metadata. The framework reads the hosted service metadata, including the DSL's generated attributes. Keep summaries and descriptions next to the operations they describe, and document the request properties in their C# message classes.

For an interactive UI, reference `Swashbuckle.AspNetCore.SwaggerUI` and configure its middleware to use the framework's OpenAPI document, as `Sample.Web` does.

```csharp
app.UseSwaggerUI(options =>
{
    options.SwaggerEndpoint("/openapi.json", "Service Description");
});
```

If an operation is missing from the document, check that the implementation is registered and that the generated or handwritten interface holds the expected operation and REST metadata. If a client receives an unexpected status, reproduce the request with raw HTTP to check the effective base path, verb, URL parameters, and credentials independently of client configuration.
