using Azure.Data.Tables;
using Azure.Identity;
using CloudTicketAzure.Functions;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

var builder = FunctionsApplication.CreateBuilder(args);

builder.Services
    .AddApplicationInsightsTelemetryWorkerService()
    .ConfigureFunctionsApplicationInsights();

builder.Services.AddSingleton(_ =>
{
    var connectionString = builder.Configuration["AzureWebJobsStorage"];
    if (!string.IsNullOrWhiteSpace(connectionString))
    {
        return new TableServiceClient(connectionString);
    }

    var tableServiceUri = builder.Configuration["AzureWebJobsStorage:tableServiceUri"];
    if (!string.IsNullOrWhiteSpace(tableServiceUri))
    {
        if (!Uri.TryCreate(tableServiceUri, UriKind.Absolute, out var uri))
        {
            throw new InvalidOperationException(
                "Invalid URI configured for 'AzureWebJobsStorage:tableServiceUri'.");
        }

        return new TableServiceClient(uri, new DefaultAzureCredential());
    }

    throw new InvalidOperationException(
        "Azure Storage is not configured. Set 'AzureWebJobsStorage' or 'AzureWebJobsStorage:tableServiceUri'.");
});
builder.Services.AddSingleton<IEmailDeliveryLog, TableEmailDeliveryLog>();

var host = builder.Build();
host.Run();
