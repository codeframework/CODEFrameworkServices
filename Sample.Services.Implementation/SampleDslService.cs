using Sample.Contracts;
using System.Threading.Tasks;

namespace Sample.Services.Implementation;

public class SampleDslService : ISampleDslService
{
    private static readonly Guid _sampleCustomerId = new("11111111-1111-4111-8111-111111111111");

    public PingResponse Ping(PingRequest request) => new()
    {
        ServerDateTime = new DateTime(2025, 1, 1, 12, 0, 0, DateTimeKind.Utc),
        Version = "1.0.0-demo",
        OperatingSystemDescription = "Sample OS",
        FrameworkDescription = "Sample .NET",
        CodeFrameworkVersion = "Sample CODE Framework"
    };

    public Task<GetCustomersResponse> GetCustomers(GetCustomersRequest request) => Task.FromResult(new GetCustomersResponse { CustomerList = CreateCustomers() });

    public Task<GetCustomerResponse> GetCustomer(GetCustomerRequest request)
    {
        var customer = FindCustomer(request.Id);
        return Task.FromResult(customer == null
            ? new GetCustomerResponse { Success = false, FailureInformation = "Sample customer was not found." }
            : new GetCustomerResponse { Customer = customer });
    }

    public Task<SaveCustomerResponse> SaveCustomer(CustomerInformation request) => Task.FromResult(new SaveCustomerResponse { Id = _sampleCustomerId });

    public Task<SaveCustomer2Response> SaveCustomer2(CustomerInformation request) => Task.FromResult(new SaveCustomer2Response { Id = _sampleCustomerId });

    public Task<DeleteCustomerResponse> DeleteCustomer(DeleteCustomerRequest request)
    {
        var customer = FindCustomer(request.Id);
        return Task.FromResult(customer == null
            ? new DeleteCustomerResponse { Success = false, FailureInformation = "Sample customer was not found." }
            : new DeleteCustomerResponse { DeletedCustomerId = customer.Id });
    }

    private static Customer FindCustomer(string id) => CreateCustomers().Find(customer => string.Equals(customer.Id, id, StringComparison.OrdinalIgnoreCase));

    private static List<Customer> CreateCustomers() =>
    [
        new() { Id = _sampleCustomerId.ToString(), Name = "Avery Morgan", Company = "Example Orchard" },
        new() { Id = "22222222-2222-4222-8222-222222222222", Name = "Rowan Ellis", Company = "Sample Lantern Co." },
        new() { Id = "33333333-3333-4333-8333-333333333333", Name = "Sage Rivera", Company = "Demo Compass Studio" }
    ];
}
