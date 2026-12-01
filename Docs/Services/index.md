# CODE Framework Services Developer Guide

Define one shared contract for each service. Every operation takes a request message and returns a response message. A service implementation can run in an ASP.NET Core host over REST/JSON or in the same process as its caller. A .NET caller uses the contract interface through `ServiceClient`. Other HTTP clients can use the REST endpoints directly.

```mermaid
flowchart LR
    DSL[".codecontract source"] --> Generator["Roslyn source generator"]
    Generator --> Contract["Shared contracts assembly"]
    Messages["C# request and response classes"] --> Contract
    Handwritten["Handwritten C# interface"] --> Contract
    Contract --> Implementation["Service implementation"]
    Contract --> Client["ServiceClient"]
    Client --> REST["ASP.NET Core REST host"]
    Client --> Local["In-process service garden"]
    REST --> Implementation
    Local --> Implementation
    MCP["Optional MCP host"] --> Implementation
```

## Start here

| Task | Guide |
| --- | --- |
| Install the DSL packages and build a contract in your project | [Enable the generator](Contract%20DSL.md#enable-the-generator) |
| Write, implement, host, and call a new service | [Build a service with the contract DSL](Quickstart.md) |
| Look up operation syntax, REST inference, documentation metadata, or compiler diagnostics | [Contract DSL reference](Contract%20DSL.md) |
| Design messages, return files, or move a handwritten interface into the DSL | [Design service contracts](Contracts.md) |
| Register services, configure routing and CORS, and expose OpenAPI | [Host services in ASP.NET Core](Hosting.md) |
| Protect HTTP requests and publish selected operations as MCP tools | [API keys and MCP](API%20Keys%20and%20MCP.md) |
| Choose a client API, configure endpoints, and handle failures | [Call services from .NET](Clients.md) |
| Run the repository samples and regression tests | [Samples and verification](Samples.md) |

## Project layout

| Project | Role |
| --- | --- |
| `CODE.Framework.Services.Contracts` | Contract attributes, shared responses, ping and file messages, and standard failure helpers. |
| `CODE.Framework.Services.Dsl` | Roslyn generator for `.codecontract` files and editor syntax definitions. |
| `CODE.Framework.Services.Client` | Typed service calls, HTTP proxies, and the in-process service garden. |
| `CODE.Framework.Services.Server.AspNetCore` | REST request handling, OpenAPI, CORS, API keys, and HTTP MCP hosting. |
| `CODE.Framework.Fundamentals` | Shared configuration and utility code, including the transparent proxy generator used by the client. |
| `Sample.*` and `CODE.Framework.Services.Tests` | Example contracts, implementations, hosts, and callers, plus generator, client, and host regression tests. |

The shared libraries and generator target .NET Standard 2.0. The ASP.NET Core host and regression tests target .NET 10. Use the .NET 10 SDK to build the solution and run the examples. The sample projects reference the generator from the checkout. For your own application, add the DSL NuGet package to the contracts project.
