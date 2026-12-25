namespace CloudTicketAzure.Infrastructure.Services;

public class IdempotencyTableInitializer : BackgroundService
{
    private static readonly TimeSpan RetryInterval = TimeSpan.FromSeconds(30);

    private readonly IServiceProvider _serviceProvider;
    private readonly ILogger<IdempotencyTableInitializer> _logger;

    public IdempotencyTableInitializer(
        IServiceProvider serviceProvider,
        ILogger<IdempotencyTableInitializer> logger)
    {
        _serviceProvider = serviceProvider;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Yield();

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var idempotencyService = _serviceProvider.GetRequiredService<IdempotencyService>();
                await idempotencyService.EnsureTableExistsAsync(stoppingToken);
                _logger.LogInformation("Idempotency table verified.");
                return;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(
                    ex,
                    "Failed to ensure idempotency table exists. Retrying in {RetryIntervalSeconds} seconds.",
                    RetryInterval.TotalSeconds);
            }

            try
            {
                await Task.Delay(RetryInterval, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
        }
    }
}
