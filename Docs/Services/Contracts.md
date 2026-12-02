# Design service contracts

Place the public interface and the messages used by its operations in a shared contracts library. Keep access to storage, authorization decisions, and other implementation dependencies in the implementing project. Both a DSL declaration and a handwritten C# interface work as the shared contract.

## Choose an interface style

The [contract DSL](Contract%20DSL.md) infers conventional message names and REST metadata. For handwritten contracts, declare the same pieces directly using the framework's Contracts namespace and `System.ServiceModel`. The contract attributes are used as metadata by the current Services runtime.

```csharp
using System.ServiceModel;
using System.Threading.Tasks;
using CODE.Framework.Services.Contracts;

namespace Sample.Contracts;

[ServiceContract]
public interface ICatalogService
{
    [OperationContract]
    [Rest(Method = RestMethods.Get, Name = "item")]
    Task<GetItemResponse> GetItem(GetItemRequest request);
}
```

This handwritten example uses the messages from the [quickstart](Quickstart.md). Choose one interface declaration for a given contract. The C# return type controls which typed client API invokes it. Over REST, the host awaits `Task<TResponse>` and writes the response payload.

## Map requests to HTTP

Use `RestAttribute.Method` for the verb and `Name` for the operation segment. A null name uses the method name. An empty name exposes the operation at the service base route. Keep combinations of verb and path distinct across operations, including those exposed at the base route.

Use public settable properties on the request type. Use their declared spelling in URLs. When you use `[DataContract]`, add `[DataMember]` to serialized properties, including properties declared on a response derived from `BaseServiceResponse`. Mark values that a typed client should pass in the URL with `[RestUrlParameter]`. The default `Named` mode emits query parameters. Use `Mode = UrlParameterMode.Inline` for path segments and `Sequence` to order multiple segments. In the DSL, use the [`named` and `inline` modifiers](Contract%20DSL.md#bind-request-properties-to-the-url). For JSON body operations, the host applies query values after deserialization, then applies route values. Path values take precedence when the same property appears in more than one place.

Choose an HTTP method and request shape together. GET lookups should have URL parameters suitable for a URL. Use a body-capable operation such as POST or PUT for structured payloads. Verify custom route patterns against both raw HTTP and `ServiceClient` if you use both. See [Host services in ASP.NET Core](Hosting.md) for registration and JSON casing.

## Return application outcomes and files

Response messages can derive from `BaseServiceResponse`, which supplies `Success` (true by default) and `FailureInformation`. Return an explicit failure response for expected application outcomes, such as a lookup with no matching item. A successfully delivered response can still report `Success = false`.

`[StandardExceptionHandling]` opts an operation or service into the framework's exception-to-response behavior. Use response types that can carry the failure information and verify the conversion for each hosting environment you use. Transport and client serialization failures are described in [Handle failures and retries](Clients.md#handle-failures-and-retries).

For downloads, return `FileResponse` or `Task<FileResponse>`, and set `FileName`, `ContentType`, and `FileBytes`. The REST host writes the file bytes and headers. Typed REST callers receive a reconstructed file response. `FileRequest` supplies a file name, content type, and bytes in a request message for uploads designed around JSON.

The framework also supplies `PingRequest` and `PingResponse`. Expose a ping operation when clients need an availability and version check. Configure access based on the environment in which the operation is exposed.

## Move an existing contract to the DSL

1. Keep the interface name, namespace, message types, and operation names. Use `sync` or `>` for existing synchronous operations.
2. Carry over the effective REST verb and exposed name, along with routes, authorization settings, and documentation attributes. Set `Method` explicitly when inference would change the verb. Set `Name = null` to keep the full C# method name as the REST name when the DSL would trim a prefix.
3. Keep request and response classes in C# with their existing members and URL annotations. Remove the handwritten interface after the DSL declares the equivalent interface.
4. Compare generated signatures and metadata with the old declaration. Exercise the existing URL, verb, request and response JSON, and authorization behavior using representative callers.
