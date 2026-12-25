using Azure.Data.Tables;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace CloudTicketAzure.Infrastructure.Health;

public class TableStorageHealthCheck : IHealthCheck
{
    private readonly TableServiceClient _tableServiceClient;
    private readonly ILogger<TableStorageHealthCheck> _logger;

    public TableStorageHealthCheck(
        TableServiceClient tableServiceClient,
        ILogger<TableStorageHealthCheck> logger)
    {
        _tableServiceClient = tableServiceClient;
        _logger = logger;
    }

    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        try
        {
            await _tableServiceClient.GetPropertiesAsync(cancellationToken);
            return HealthCheckResult.Healthy();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Table Storage health check failed.");
            return HealthCheckResult.Degraded();
        }
    }
}
