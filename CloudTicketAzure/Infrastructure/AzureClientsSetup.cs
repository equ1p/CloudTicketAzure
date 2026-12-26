using Azure.Core;
using Azure.Data.Tables;
using Azure.Identity;
using Azure.Messaging.ServiceBus;

namespace CloudTicketAzure.Infrastructure;

public static class AzureClientsSetup
{
    public static IServiceCollection AddCloudTicketAzureClients(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.AddSingleton<TokenCredential>(_ => new DefaultAzureCredential());

        services.AddSingleton(sp => CreateTableServiceClient(configuration, sp));
        services.AddSingleton(sp => CreateServiceBusClient(configuration, sp));

        return services;
    }

    private static TableServiceClient CreateTableServiceClient(
        IConfiguration configuration,
        IServiceProvider serviceProvider)
    {
        var options = new TableClientOptions();
        options.Retry.MaxRetries = 2;
        options.Retry.Delay = TimeSpan.FromMilliseconds(200);
        options.Retry.NetworkTimeout = TimeSpan.FromSeconds(5);

        var connectionString = configuration.GetConnectionString("AzureTableStorage");
        if (!string.IsNullOrWhiteSpace(connectionString))
        {
            return new TableServiceClient(connectionString, options);
        }

        var serviceUri = configuration["AzureTableStorage:ServiceUri"];
        if (!string.IsNullOrWhiteSpace(serviceUri))
        {
            if (!Uri.TryCreate(serviceUri, UriKind.Absolute, out var uri))
            {
                throw new InvalidOperationException(
                    "Invalid URI configured for 'AzureTableStorage:ServiceUri'.");
            }

            var credential = serviceProvider.GetRequiredService<TokenCredential>();
            return new TableServiceClient(uri, credential, options);
        }

        throw new InvalidOperationException(
            "Azure Table Storage is not configured. Set 'ConnectionStrings:AzureTableStorage' or 'AzureTableStorage:ServiceUri'.");
    }

    private static ServiceBusClient CreateServiceBusClient(
        IConfiguration configuration,
        IServiceProvider serviceProvider)
    {
        var connectionString = configuration.GetConnectionString("AzureServiceBus");
        if (!string.IsNullOrWhiteSpace(connectionString))
        {
            return new ServiceBusClient(connectionString);
        }

        var fullyQualifiedNamespace = configuration["AzureServiceBus:FullyQualifiedNamespace"];
        if (!string.IsNullOrWhiteSpace(fullyQualifiedNamespace))
        {
            var credential = serviceProvider.GetRequiredService<TokenCredential>();
            return new ServiceBusClient(fullyQualifiedNamespace, credential);
        }

        throw new InvalidOperationException(
            "Azure Service Bus is not configured. Set 'ConnectionStrings:AzureServiceBus' or 'AzureServiceBus:FullyQualifiedNamespace'.");
    }
}
