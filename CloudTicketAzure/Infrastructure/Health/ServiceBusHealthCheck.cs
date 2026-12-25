using Azure.Messaging.ServiceBus;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace CloudTicketAzure.Infrastructure.Health;

public class ServiceBusHealthCheck : IHealthCheck
{
    private const string QueueName = "email-queue";

    private readonly ServiceBusClient _serviceBusClient;
    private readonly ILogger<ServiceBusHealthCheck> _logger;

    public ServiceBusHealthCheck(
        ServiceBusClient serviceBusClient,
        ILogger<ServiceBusHealthCheck> logger)
    {
        _serviceBusClient = serviceBusClient;
        _logger = logger;
    }

    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        try
        {
            await using var receiver = _serviceBusClient.CreateReceiver(QueueName);
            await receiver.PeekMessageAsync(cancellationToken: cancellationToken);
            return HealthCheckResult.Healthy();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Service Bus health check failed.");
            return HealthCheckResult.Degraded();
        }
    }
}
