using Azure.Core;
using Azure.Data.Tables;
using Azure.Identity;
using Azure.Messaging.ServiceBus;
using CloudTicketAzure.Infrastructure;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace CloudTicketAzure.IntegrationTests.Configuration;

public sealed class AzureClientsSetupTests
{
    private const string SampleTableConnectionString =
        "DefaultEndpointsProtocol=http;AccountName=devstoreaccount1;" +
        "AccountKey=Eby8vdM02xNOcqFlqUwJPLlmEtlCDXJ1OUzFT50uSRZ6IFsuFq2UVErCz4I6tq/K1SZFPTOtr/KBHBeksoGMGw==;" +
        "TableEndpoint=http://127.0.0.1:10002/devstoreaccount1;";

    private const string SampleServiceBusConnectionString =
        "Endpoint=sb://cloudticket-connstr.servicebus.windows.net/;" +
        "SharedAccessKeyName=RootManageSharedAccessKey;" +
        "SharedAccessKey=dGVzdC1zaGFyZWQtYWNjZXNzLWtleS12YWx1ZQ==;";

    [Fact]
    public void TableServiceClient_uses_connection_string_when_configured()
    {
        using var provider = BuildProvider(new Dictionary<string, string?>
        {
            ["ConnectionStrings:AzureTableStorage"] = SampleTableConnectionString
        });

        var client = provider.GetRequiredService<TableServiceClient>();

        Assert.Equal(new Uri("http://127.0.0.1:10002/devstoreaccount1"), client.Uri);
    }

    [Fact]
    public void TableServiceClient_uses_service_uri_when_connection_string_absent()
    {
        using var provider = BuildProvider(new Dictionary<string, string?>
        {
            ["AzureTableStorage:ServiceUri"] = "https://cloudticketmi.table.core.windows.net"
        });

        var client = provider.GetRequiredService<TableServiceClient>();

        Assert.Equal(new Uri("https://cloudticketmi.table.core.windows.net"), client.Uri);
    }

    [Fact]
    public void TableServiceClient_prefers_connection_string_over_service_uri()
    {
        using var provider = BuildProvider(new Dictionary<string, string?>
        {
            ["ConnectionStrings:AzureTableStorage"] = SampleTableConnectionString,
            ["AzureTableStorage:ServiceUri"] = "https://cloudticketmi.table.core.windows.net"
        });

        var client = provider.GetRequiredService<TableServiceClient>();

        Assert.Equal(new Uri("http://127.0.0.1:10002/devstoreaccount1"), client.Uri);
    }

    [Fact]
    public void TableServiceClient_throws_InvalidOperationException_only_on_resolution_when_unconfigured()
    {
        using var provider = BuildProvider(new Dictionary<string, string?>());

        var ex = Assert.Throws<InvalidOperationException>(
            () => provider.GetRequiredService<TableServiceClient>());

        Assert.Contains("AzureTableStorage", ex.Message);
    }

    [Fact]
    public void TableServiceClient_throws_InvalidOperationException_only_on_resolution_when_service_uri_invalid()
    {
        using var provider = BuildProvider(new Dictionary<string, string?>
        {
            ["AzureTableStorage:ServiceUri"] = "not-a-valid-uri"
        });

        var ex = Assert.Throws<InvalidOperationException>(
            () => provider.GetRequiredService<TableServiceClient>());

        Assert.Contains("AzureTableStorage:ServiceUri", ex.Message);
    }

    [Fact]
    public async Task ServiceBusClient_uses_connection_string_when_configured()
    {
        await using var provider = BuildProvider(new Dictionary<string, string?>
        {
            ["ConnectionStrings:AzureServiceBus"] = SampleServiceBusConnectionString
        });

        var client = provider.GetRequiredService<ServiceBusClient>();

        Assert.Equal("cloudticket-connstr.servicebus.windows.net", client.FullyQualifiedNamespace);
    }

    [Fact]
    public async Task ServiceBusClient_uses_fully_qualified_namespace_when_connection_string_absent()
    {
        await using var provider = BuildProvider(new Dictionary<string, string?>
        {
            ["AzureServiceBus:FullyQualifiedNamespace"] = "cloudticket-mi.servicebus.windows.net"
        });

        var client = provider.GetRequiredService<ServiceBusClient>();

        Assert.Equal("cloudticket-mi.servicebus.windows.net", client.FullyQualifiedNamespace);
    }

    [Fact]
    public async Task ServiceBusClient_prefers_connection_string_over_fully_qualified_namespace()
    {
        await using var provider = BuildProvider(new Dictionary<string, string?>
        {
            ["ConnectionStrings:AzureServiceBus"] = SampleServiceBusConnectionString,
            ["AzureServiceBus:FullyQualifiedNamespace"] = "cloudticket-mi.servicebus.windows.net"
        });

        var client = provider.GetRequiredService<ServiceBusClient>();

        Assert.Equal("cloudticket-connstr.servicebus.windows.net", client.FullyQualifiedNamespace);
    }

    [Fact]
    public void ServiceBusClient_throws_InvalidOperationException_only_on_resolution_when_unconfigured()
    {
        using var provider = BuildProvider(new Dictionary<string, string?>());

        var ex = Assert.Throws<InvalidOperationException>(
            () => provider.GetRequiredService<ServiceBusClient>());

        Assert.Contains("AzureServiceBus", ex.Message);
    }

    [Fact]
    public void TokenCredential_is_registered_as_shared_DefaultAzureCredential_singleton()
    {
        using var provider = BuildProvider(new Dictionary<string, string?>());

        var first = provider.GetRequiredService<TokenCredential>();
        var second = provider.GetRequiredService<TokenCredential>();

        Assert.IsType<DefaultAzureCredential>(first);
        Assert.Same(first, second);
    }

    [Fact]
    public void SqlAuthenticationProvider_discovers_ActiveDirectoryDefault_provider()
    {
        var provider = SqlAuthenticationProvider.GetProvider(SqlAuthenticationMethod.ActiveDirectoryDefault);

        Assert.NotNull(provider);
        Assert.IsType<ActiveDirectoryAuthenticationProvider>(provider);
    }

    private static ServiceProvider BuildProvider(IDictionary<string, string?> values)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(values)
            .Build();

        var services = new ServiceCollection();
        services.AddCloudTicketAzureClients(configuration);
        return services.BuildServiceProvider();
    }
}
