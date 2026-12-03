using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using CODE.Framework.Services.Client;
using CODE.Framework.Services.Contracts;
using CODE.Framework.Services.Server.AspNetCore;
using CODE.Framework.Services.Server.AspNetCore.Configuration;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Sample.Contracts;
using Xunit;

namespace CODE.Framework.Services.Tests;

public class HttpServiceTests(HttpServiceFixture host) : IClassFixture<HttpServiceFixture>
{
    [Fact]
    public async Task Sample_authentication_accepts_json_post_and_rejects_the_legacy_get_route()
    {
        var url = new Uri(new Uri(host.ServiceUrl), "/api/users/authenticate");
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };

        using var body = new StringContent("""{"userName":"demo@example.com","password":"demo-password","rememberMe":false}""", System.Text.Encoding.UTF8, "application/json");
        using var post = await client.PostAsync(url, body);
        Assert.Equal(HttpStatusCode.OK, post.StatusCode);
        var authentication = Assert.IsType<AuthenticateUserResponse>(await post.Content.ReadFromJsonAsync<AuthenticateUserResponse>());
        Assert.True(authentication.Success);
        Assert.NotEqual(Guid.Empty, authentication.Id);

        using var legacyGet = await client.GetAsync($"{url}/demo-user/demo-password");
        Assert.Equal(HttpStatusCode.NotFound, legacyGet.StatusCode);
    }

    [Fact]
    public async Task Sample_dsl_service_exposes_fixed_customer_data()
    {
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(15), BaseAddress = new Uri(new Uri(host.ServiceUrl), "/api/dsl/") };
        var ping = await client.GetFromJsonAsync<PingResponse>("Ping");
        Assert.Equal("1.0.0-demo", ping.Version);
        var customers = await client.GetFromJsonAsync<GetCustomersResponse>("Customers");
        var sampleCustomer = Assert.Single(customers.CustomerList, customer => customer.Name == "Avery Morgan");
        var customerRoute = $"Customer/{sampleCustomer.Id}";
        var lookup = await client.GetFromJsonAsync<GetCustomerResponse>(customerRoute);
        Assert.Equal(sampleCustomer.Name, lookup.Customer.Name);

        foreach (var verb in new[] { HttpMethod.Post, HttpMethod.Put })
        {
            using var message = new HttpRequestMessage(verb, customerRoute)
            {
                Content = new StringContent("""{"fullName":"Example request"}""", Encoding.UTF8, "application/json")
            };
            using var response = await client.SendAsync(message);
            response.EnsureSuccessStatusCode();
            var save = await response.Content.ReadFromJsonAsync<SaveCustomerResponse>();
            Assert.Equal(Guid.Parse(sampleCustomer.Id), save.Id);
        }

        using var delete = await client.DeleteAsync(customerRoute);
        delete.EnsureSuccessStatusCode();
        var deletion = await delete.Content.ReadFromJsonAsync<DeleteCustomerResponse>();
        Assert.Equal(sampleCustomer.Id, deletion.DeletedCustomerId);
        Assert.True((await client.GetFromJsonAsync<GetCustomerResponse>(customerRoute)).Success);
        Assert.False((await client.GetFromJsonAsync<GetCustomerResponse>("Customer/missing")).Success);
    }

    [Theory]
    [InlineData("Calculate")]
    [InlineData("Lookup")]
    [InlineData("Replace")]
    [InlineData("Remove")]
    public async Task ServiceClient_round_trip_executes_requested_operation(string operation)
    {
        var request = NewRequest();
        CalculationResponse response = null;
        var callbackCompleted = false;
        await Task.Run(() => ServiceClient.Call<ITestService>(service =>
        {
            response = operation switch
            {
                "Calculate" => service.Calculate(request),
                "Lookup" => service.Lookup(request),
                "Replace" => service.Replace(request),
                "Remove" => service.Remove(request),
                _ => throw new ArgumentOutOfRangeException(nameof(operation))
            };
            callbackCompleted = true;
        }, host.ServiceUrl)).WaitAsync(TimeSpan.FromSeconds(15));

        // Assertions must be OUTSIDE Call: the current client swallows callback exceptions.
        Assert.True(callbackCompleted);
        AssertResponse(request, response);
        AssertExecution(request, operation);
    }

    [Fact]
    public async Task PostOrPut_registers_two_verbs_for_one_operation()
    {
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        foreach (var verb in new[] { HttpMethod.Post, HttpMethod.Put })
        {
            var request = NewRequest();
            using var message = new HttpRequestMessage(verb, $"{host.ServiceUrl}/calculation/{request.RequestId}")
            {
                Content = new StringContent(JsonSerializer.Serialize(new { request.Left, request.Right, request.Text }, JsonSerializerOptions.Web), Encoding.UTF8, "application/json")
            };
            using var response = await client.SendAsync(message);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            AssertResponse(request, await response.Content.ReadFromJsonAsync<CalculationResponse>());
            AssertExecution(request, nameof(ITestService.SaveCalculation));
        }

        var otherRequest = NewRequest();
        var url = $"{host.ServiceUrl}/calculation/{otherRequest.RequestId}";
        using var get = await client.GetAsync(url);
        using var options = new HttpRequestMessage(HttpMethod.Options, url);
        using var optionsResponse = await client.SendAsync(options);
        Assert.Equal(HttpStatusCode.NotFound, get.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, optionsResponse.StatusCode);
        Assert.DoesNotContain(host.Log.Entries, entry => entry.RequestId == otherRequest.RequestId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PostOrPut_typed_client_uses_POST_and_the_exposed_name(bool useOptions)
    {
        var request = NewRequest();
        var receivedMethods = new ConcurrentQueue<string>();
        host.InterceptRequest = context =>
        {
            if (context.Request.Path == $"/test/calculation/{request.RequestId}") receivedMethods.Enqueue(context.Request.Method);
            return Task.FromResult(false);
        };

        try
        {
            CalculationResponse response = null;
            await Task.Run(() =>
            {
                if (useOptions)
                    ServiceClient.Call<ITestService>(new ServiceCallOptions(), service => response = service.SaveCalculation(request), host.ServiceUrl);
                else
                    response = ServiceClient.GetChannelDedicated<ITestService>(host.ServiceUrl).SaveCalculation(request);
            }).WaitAsync(TimeSpan.FromSeconds(15));

            Assert.Equal(HttpMethods.Post, Assert.Single(receivedMethods));
            AssertResponse(request, response);
            AssertExecution(request, nameof(ITestService.SaveCalculation));
        }
        finally
        {
            host.InterceptRequest = null;
        }
    }

    [Fact]
    public async Task PostOrPut_OpenApi_lists_distinct_operations_with_the_same_shape()
    {
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        var url = new Uri(new Uri(host.ServiceUrl), "/openapi.json");
        using var document = JsonDocument.Parse(await client.GetStringAsync(url));
        var path = Assert.Single(document.RootElement.GetProperty("paths").EnumerateObject(), item => item.Name == "/test/calculation/{RequestId}").Value;
        Assert.Equal(new[] { "post", "put" }, path.EnumerateObject().Select(item => item.Name).Order());
        var post = path.GetProperty("post");
        var put = path.GetProperty("put");
        Assert.NotEqual(post.GetProperty("operationId").GetString(), put.GetProperty("operationId").GetString());
        Assert.Equal(post.GetProperty("requestBody").GetRawText(), put.GetProperty("requestBody").GetRawText());
        Assert.Equal(post.GetProperty("responses").GetRawText(), put.GetProperty("responses").GetRawText());
        Assert.Equal(post.GetProperty("parameters").GetRawText(), put.GetProperty("parameters").GetRawText());
    }

    [Fact]
    public async Task PostOrPut_rejects_a_duplicate_route_registration()
    {
        var previousConfiguration = ServiceHandlerConfiguration.Current;
        try
        {
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = [] });
            builder.Services.AddHostedServices(config =>
            {
                config.Services.Clear();
                config.Services.Add(new ServiceHandlerConfigurationInstance { ServiceType = typeof(TestService), RouteBasePath = "/collision" });
                config.Services.Add(new ServiceHandlerConfigurationInstance { ServiceType = typeof(TestService), RouteBasePath = "/collision" });
            });
            await using var app = builder.Build();

            var exception = Assert.Throws<InvalidOperationException>(() => app.UseServiceHandler());
            Assert.Contains("/collision/calculation/{requestid}", exception.Message);
            Assert.Contains("already handles POST", exception.Message);
        }
        finally
        {
            ServiceHandlerConfiguration.Current = previousConfiguration;
        }
    }

    [Fact]
    public async Task File_response_preserves_binary_bytes_and_headers()
    {
        var request = NewRequest();
        FileResponse response = null;
        await Task.Run(() => ServiceClient.Call<ITestService>(service => response = service.Download(request), host.ServiceUrl)).WaitAsync(TimeSpan.FromSeconds(15));
        Assert.NotNull(response);
        Assert.Equal(request.RequestId.ToByteArray(), response.FileBytes);
        Assert.Equal("receipt.bin", response.FileName);
        Assert.Equal("application/octet-stream", response.ContentType);
        AssertExecution(request, "Download");
    }

    [Fact]
    public async Task Standard_exception_handling_returns_failure_message()
    {
        var request = NewRequest();
        CalculationResponse response = null;
        await Task.Run(() => ServiceClient.Call<ITestService>(service => response = service.Fail(request), host.ServiceUrl)).WaitAsync(TimeSpan.FromSeconds(15));
        Assert.NotNull(response);
        Assert.False(response.Success);
        Assert.False(string.IsNullOrWhiteSpace(response.FailureInformation));
        AssertExecution(request, "Fail");
    }

    [Fact]
    public async Task Concurrent_requests_keep_messages_separate()
    {
        var requests = Enumerable.Range(0, 12).Select(index => NewRequest(index)).ToArray();
        var responses = await Task.WhenAll(requests.Select(request => Task.Run(() =>
            ServiceClient.GetChannelDedicated<ITestService>(host.ServiceUrl).Calculate(request)))).WaitAsync(TimeSpan.FromSeconds(15));
        for (var index = 0; index < requests.Length; index++)
        {
            AssertResponse(requests[index], responses[index]);
            AssertExecution(requests[index], "Calculate");
        }
    }

    private static CalculationRequest NewRequest(int left = 17) => new() { RequestId = Guid.NewGuid(), Left = left, Right = 25, Text = "Maui café & tea + / ?" };

    private void AssertResponse(CalculationRequest request, CalculationResponse response)
    {
        Assert.NotNull(response);
        Assert.True(response.Success);
        Assert.Equal(request.RequestId, response.RequestId);
        Assert.Equal(host.Log.ServerId, response.ServerId);
        Assert.Equal(request.Left + request.Right, response.Total);
        Assert.Equal(request.Text, response.Text);
    }

    private void AssertExecution(CalculationRequest request, string operation)
    {
        var execution = Assert.Single(host.Log.Entries, entry => entry.RequestId == request.RequestId);
        Assert.Equal(new Execution(request.RequestId, request.Left, request.Right, request.Text, operation), execution);
    }
}
