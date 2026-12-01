using Sample.Contracts;
using System.Threading.Tasks;

namespace Sample.Services.Implementation;

public class SampleDslService : ISampleDslService
{
    public async Task<DeleteCustomerResponse> DeleteCustomer(DeleteCustomerRequest request)
    {
        throw new NotImplementedException();
    }

    public async Task<GetCustomerResponse> GetCustomer(GetCustomerRequest request)
    {
        throw new NotImplementedException();
    }

    public async Task<GetCustomersResponse> GetCustomers(GetCustomersRequest request)
    {
        throw new NotImplementedException();
    }

    public PingResponse Ping(PingRequest request)
    {
        throw new NotImplementedException();
    }

    public async Task<GetCustomersResponse> PutCustomer(GetCustomersRequest request)
    {
        throw new NotImplementedException();
    }
}
