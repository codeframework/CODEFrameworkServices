# Call services from .NET

Reference `CODE.Framework.Services.Client` and the assembly containing the service interface and its messages. Ordinary callers work with that interface. Configure the destination at startup through CODE Framework configuration sources.

## Configure a REST endpoint

The client defaults to REST/JSON when no protocol setting is supplied. For the [quickstart](Quickstart.md), configure the following in the caller.

```csharp
using CODE.Framework.Fundamentals.Configuration;

var settings = ConfigurationSettings.Sources["Memory"].Settings;
settings["ServiceProtocol:ICatalogService"] = "Rest";
settings["RestServiceUrl:ICatalogService"] = "http://localhost:5008/api/catalog";
```

The key suffix is the contract's simple name. Supply the service base URL. The interface metadata supplies the verb and operation path. An explicit URL argument overrides the configured REST endpoint for that channel. Protocol selection still comes from configuration.

In ASP.NET Core, put client settings in an `ApplicationSettings` section and register a `DictionarySettings` source from `ApplicationSettingsJsonHelper.GetDictionaryFromSection(builder.Configuration)`. Insert it after Memory to retain the usual Memory override. The dictionary captures a snapshot. After changing the source, clear the specific key with `ServiceClient.ClearSettingsCache(key)` and create a new channel. Call `ClearSettingsCache()` to refresh all cached resolutions. Existing channels retain their original settings. See [API keys and MCP](API%20Keys%20and%20MCP.md#configure-typed-clients) for credentials and rotation.

## Choose a call API

| API | Use |
| --- | --- |
| `CallAsync<TService, TResult>` | Await a task-returning operation and return a result from the callback. |
| `CallAsync<TService>` | Await a callback that calls one or more task-returning operations. |
| `Call<TService>(options, action)` | Invoke synchronous operations with explicit failure policy and optional per-operation retries. |
| `Call<TService>(action)` | Preserve legacy behavior, including callback exception suppression and any configured callback retry. |
| `GetChannelDedicated<TService>` | Keep a typed legacy channel for direct calls. Recreate it to pick up updated settings. |

The async client operations must return `Task<TResponse>`. Mixed contracts are allowed. Use the corresponding API for each member's return type. Keep synchronous callbacks synchronous and await every service task used in an async callback.

```csharp
using CODE.Framework.Services.Client;
using Sample.Contracts;

var response = await ServiceClient.CallAsync<ICatalogService, GetItemResponse>(
    new ServiceCallOptions { CancellationToken = cancellationToken },
    service => service.GetItem(new GetItemRequest { Sku = "A-123" }));
```

The supplied token cancels REST I/O and retry waits. In process, it can cancel the wait for a service task. In either transport, cancellation does not interrupt arbitrary callback code or guarantee that work already started by the service will stop.

## Handle failures and retries

Inspect the service response for application outcomes, such as `Success = false`. With the options-based APIs and `CallAsync`, exceptions propagate by default. HTTP failures surface as `ServiceTransportException` with the status code when available. Payload errors remain serialization errors. Explicit suppression returns the default result on a result-returning async call. Cancellation still propagates.

The options-based retry policy requires both a higher `MaxAttempts` and a `CanRetryOperation` predicate that identifies operations the application can safely repeat. `MaxAttempts` includes the first attempt. Only a failed REST operation with a qualifying transient error is retried. A canceled wait can leave server-side work running. Eligible HTTP statuses are 408, 429, 502, 503, and 504. The client also recognizes a limited set of transient socket errors. Keep legacy calls in mind when migrating. Their retry replays the entire callback.

## Run the same contract in process

Reference the implementation from the calling application and register it once during startup. The same typed call can then use local execution.

```csharp
ServiceGardenLocal.AddServiceHost(typeof(CatalogService), typeof(ICatalogService));
ConfigurationSettings.Sources["Memory"].Settings["ServiceProtocol:ICatalogService"] = "InProcess";
ServiceClient.ClearSettingsCache("ServiceProtocol:ICatalogService");
```

The service garden retains the registered service proxy and implementation. Design for concurrent callers and configure constructor dependencies before registration. This path bypasses HTTP authentication, serialization, and retries. For constructor dependencies registered with the garden, use `ServiceGardenLocal.InjectTransientDependency<TInterface, TConcrete>()` or `InjectSingletonDependency<TInterface, TConcrete>()` before registering the service.
