# API keys and MCP

Add a service-level API-key validator to protect REST requests and MCP tool execution. Enable HTTP MCP hosting separately, and select the operations that clients can discover as tools.

## Require an API key

Implement `IApiKeyHandler.CheckApiKeyAsync(Type contractType, string? key, ServiceHandlerRequestContext context, CancellationToken cancellationToken)` and return whether the supplied key is allowed. Use the supplied cancellation token for I/O. The `context` includes the operation, headers, caller information, and the HTTP request. The handler instance is shared by concurrent requests. Keep it thread-safe and use the context only during the request.

Set `ApiKeyHandler` on the relevant service registration inside `AddHostedServices`. This example assumes your application has created `catalogKeyHandler` as an `IApiKeyHandler` using its own key store.

```csharp
config.Services.Add(new()
{
    ServiceType = typeof(CatalogService),
    RouteBasePath = "/api/catalog",
    ApiKeyHandler = catalogKeyHandler
});
```

The default header is `X-Api-Key`. Set `ApiKeyHeaderName` to use another name. A missing header is passed to the validator as null. Returning false yields HTTP 401 and a `WWW-Authenticate: ApiKey realm="services"` challenge. Multiple header fields produce HTTP 400. An unexpected validator exception yields a generic HTTP 500. The application supplies key storage, rotation, and validation policy.

Validation occurs before service execution and before the configured `OnAuthorize` hook. Passing validation leaves identity and roles to the application's authentication and authorization configuration. Use `OnAuthorize` for service-specific access checks. For cross-origin REST clients, include the key header in the allowed CORS headers. Preflight requests can run without the key. OpenAPI describes the key header on protected REST operations.

## Configure typed clients

Set `RestServiceApiKey:ICatalogService` in a CODE Framework configuration source with the credential from your application's secret provider. Set `RestServiceApiKeyHeaderName:ICatalogService` when the server uses a different name. These settings follow the contract, including calls that supply an explicit base URL. Use HTTPS for real credentials. Key-bearing REST requests disable automatic redirects.

Override the key or header for an individual options-based call with `ServiceCallOptions.ApiKey` and `ApiKeyHeaderName`. A null override uses the configured value. An empty key suppresses the header. The client resolves credentials when it creates a channel. After updating the source during rotation, clear the corresponding cache entry, for example `ServiceClient.ClearSettingsCache("RestServiceApiKey:ICatalogService")`. Create a new channel to use the updated key. HTTP 401 is outside the retry policy.

## Publish selected operations as MCP tools

Call `app.UseMcpHandler()` after registering the hosted services. The default MCP route is `/mcp`. Set `McpRouteBasePath` in a service configuration to use a different route. Multiple services can share a route.

Add `[AiTool]` to an operation you want to expose. For example, add the attribute to the quickstart's DSL declaration, after the documentation keys and alongside its REST attribute.

```text
summary: Looks up an item by SKU.
[Rest(Method = RestMethods.Get, Name = "item")]
[AiTool(Title = "Look up catalog item")]
GetItem();
```

An MCP client connects to the HTTP endpoint and discovers the published tool names and input schemas with `tools/list`. Invoke a tool by its advertised name and provide arguments matching its schema. A tool can use the same request message, implementation, and validation as the REST operation. Enable tools deliberately and describe the operation and its inputs so clients can distinguish lookups from operations that change data.

The MCP HTTP handler checks configured hosts and origins. Use `MCP:AllowedHosts` and `MCP:AllowedOrigins` to set explicit values. They fall back to `AllowedHosts` and the Services CORS origin setting, respectively. The service API-key validator runs for tool calls before the framework deserializes arguments and executes the operation. MCP initialization and tool listing remain accessible without a service API key, subject to the host and origin checks. API-key validation is a tool-execution gate. MCP OAuth authorization requires its own integration.

The [sample walkthrough](Samples.md#try-rest-openapi-and-api-key-validation) shows the working customer endpoints and demo credential.
