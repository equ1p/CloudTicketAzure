using CloudTicketAzure.Core.Interfaces;
using CloudTicketAzure.Infrastructure.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace CloudTicketAzure.IntegrationTests.Infrastructure;

public sealed class CloudTicketApiFactory : WebApplicationFactory<Program>
{
    private const string DummyServiceBusConnectionString =
        "Endpoint=sb://localhost;SharedAccessKeyName=RootManageSharedAccessKey;SharedAccessKey=SAS_KEY_VALUE;UseDevelopmentEmulator=true;";

    private readonly string _sqlConnectionString;
    private readonly string _tableStorageConnectionString;
    private readonly bool _enableOutboxProcessor;

    public CloudTicketApiFactory(
        string sqlConnectionString,
        string tableStorageConnectionString,
        FakeServiceBusPublisher? publisher = null,
        bool enableOutboxProcessor = true)
    {
        _sqlConnectionString = sqlConnectionString;
        _tableStorageConnectionString = tableStorageConnectionString;
        _enableOutboxProcessor = enableOutboxProcessor;
        Publisher = publisher ?? new FakeServiceBusPublisher();
    }

    public FakeServiceBusPublisher Publisher { get; }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("ConnectionStrings:DefaultConnection", _sqlConnectionString);
        builder.UseSetting("ConnectionStrings:AzureTableStorage", _tableStorageConnectionString);
        builder.UseSetting("ConnectionStrings:AzureServiceBus", DummyServiceBusConnectionString);
        builder.UseSetting("RateLimiting:BuyPermitLimit", "100000");
        builder.UseSetting("RateLimiting:ApiPermitLimit", "100000");

        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IServiceBusPublisher>();
            services.AddSingleton<IServiceBusPublisher>(Publisher);

            if (!_enableOutboxProcessor)
            {
                var outboxDescriptors = services
                    .Where(d => d.ServiceType == typeof(IHostedService)
                                && d.ImplementationType == typeof(OutboxProcessor))
                    .ToList();

                foreach (var descriptor in outboxDescriptors)
                {
                    services.Remove(descriptor);
                }
            }
        });
    }
}
