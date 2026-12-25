using CloudTicketAzure.Infrastructure.Data;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace CloudTicketAzure.Infrastructure.Health;

public class SqlHealthCheck : IHealthCheck
{
    private readonly ApplicationDbContext _dbContext;
    private readonly ILogger<SqlHealthCheck> _logger;

    public SqlHealthCheck(ApplicationDbContext dbContext, ILogger<SqlHealthCheck> logger)
    {
        _dbContext = dbContext;
        _logger = logger;
    }

    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var canConnect = await _dbContext.Database.CanConnectAsync(cancellationToken);
            if (canConnect)
            {
                return HealthCheckResult.Healthy();
            }

            _logger.LogWarning("SQL Server health check returned false from CanConnectAsync.");
            return HealthCheckResult.Unhealthy();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "SQL Server health check failed.");
            return HealthCheckResult.Unhealthy();
        }
    }
}
