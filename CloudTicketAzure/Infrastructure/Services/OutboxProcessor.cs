using CloudTicketAzure.Core.Interfaces;
using CloudTicketAzure.Infrastructure.Data;
using CloudTicketAzure.Infrastructure.Data.Configurations;
using Microsoft.EntityFrameworkCore;

namespace CloudTicketAzure.Infrastructure.Services;

public class OutboxProcessor : BackgroundService
{
    public const int BatchSize = 50;
    public const int MaxAttempts = 10;

    private static readonly TimeSpan ClaimLeaseDuration = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan BaseRetryDelay = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan MaxRetryDelay = TimeSpan.FromMinutes(5);

    private readonly IServiceProvider _serviceProvider;
    private readonly ILogger<OutboxProcessor> _logger;
    private readonly TimeSpan _pollingInterval = TimeSpan.FromSeconds(5);

    public OutboxProcessor(IServiceProvider serviceProvider, ILogger<OutboxProcessor> logger)
    {
        _serviceProvider = serviceProvider;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("OutboxProcessor started.");

        while (!stoppingToken.IsCancellationRequested)
        {
            var batchCount = 0;

            try
            {
                batchCount = await ProcessOutboxMessagesAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error processing outbox messages.");
            }

            if (batchCount < BatchSize)
            {
                await Task.Delay(_pollingInterval, stoppingToken);
            }
        }
    }

    private async Task<int> ProcessOutboxMessagesAsync(CancellationToken cancellationToken)
    {
        using var scope = _serviceProvider.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var publisher = scope.ServiceProvider.GetRequiredService<IServiceBusPublisher>();

        var now = DateTime.UtcNow;
        var leaseUntil = now + ClaimLeaseDuration;

        // Atomically claim a batch of due messages by setting a temporary lease on NextAttemptAt.
        // ROWLOCK, UPDLOCK, READPAST ensures concurrent instances claim disjoint batches.
        // If this processor crashes before saving a message's outcome, the row becomes claimable
        // again automatically once ClaimLeaseDuration expires.
        var messages = await dbContext.OutboxMessages
            .FromSql($"""
                WITH cte AS (
                    SELECT TOP ({BatchSize}) *
                    FROM [OutboxMessages] WITH (ROWLOCK, UPDLOCK, READPAST)
                    WHERE [ProcessedOn] IS NULL
                      AND [AttemptCount] < {MaxAttempts}
                      AND ([NextAttemptAt] IS NULL OR [NextAttemptAt] <= {now})
                    ORDER BY [OccurredOn]
                )
                UPDATE cte SET [NextAttemptAt] = {leaseUntil}
                OUTPUT inserted.*;
                """)
            .ToListAsync(cancellationToken);

        if (messages.Count == 0)
            return 0;

        _logger.LogInformation("Processing {Count} outbox messages.", messages.Count);

        foreach (var message in messages.OrderBy(m => m.OccurredOn))
        {
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                await publisher.PublishAsync(message.Id, message.Content, message.Type);

                message.ProcessedOn = DateTime.UtcNow;
                message.Error = null;
                message.NextAttemptAt = null;

                _logger.LogInformation(
                    "Outbox message {MessageId} of type {Type} sent to Service Bus.",
                    message.Id, message.Type);
            }
            catch (Exception ex)
            {
                message.AttemptCount++;
                message.Error = TruncateError(ex.Message);

                if (message.AttemptCount >= MaxAttempts)
                {
                    message.NextAttemptAt = null;
                    _logger.LogError(ex,
                        "Outbox message {MessageId} reached max attempts ({AttemptCount}) and will not be retried.",
                        message.Id, message.AttemptCount);
                }
                else
                {
                    message.NextAttemptAt = DateTime.UtcNow + CalculateRetryDelay(message.AttemptCount);
                    _logger.LogWarning(ex,
                        "Failed to send outbox message {MessageId} on attempt {AttemptCount}/{MaxAttempts}. Next attempt at {NextAttemptAt}.",
                        message.Id, message.AttemptCount, MaxAttempts, message.NextAttemptAt);
                }
            }

            try
            {
                await dbContext.SaveChangesAsync(cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                _logger.LogError(ex,
                    "Failed to save state for outbox message {MessageId}.",
                    message.Id);
                dbContext.Entry(message).State = EntityState.Detached;
            }
        }

        return messages.Count;
    }

    private static string TruncateError(string error)
    {
        return error.Length <= OutboxMessageConfiguration.ErrorMaxLength
            ? error
            : error[..OutboxMessageConfiguration.ErrorMaxLength];
    }

    private static TimeSpan CalculateRetryDelay(int attemptCount)
    {
        var exponent = Math.Max(0, attemptCount - 1);
        var delaySeconds = BaseRetryDelay.TotalSeconds * Math.Pow(2, exponent);
        return TimeSpan.FromSeconds(Math.Min(delaySeconds, MaxRetryDelay.TotalSeconds));
    }
}