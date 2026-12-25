using System.Text.Json;
using Azure.Data.Tables;
using CloudTicketAzure.Functions;
using CloudTicketAzure.IntegrationTests.Infrastructure;
using Microsoft.Extensions.Logging;

namespace CloudTicketAzure.IntegrationTests.Functions;

public sealed class TableEmailDeliveryLogTests
{
    private readonly IntegrationTestFixture _fixture;

    public TableEmailDeliveryLogTests(IntegrationTestFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task Duplicate_delivery_skips_second_send_and_records_sent_state()
    {
        var ct = TestContext.Current.CancellationToken;
        var tableServiceClient = new TableServiceClient(_fixture.AzuriteConnectionString);
        var deliveryLog = new TableEmailDeliveryLog(tableServiceClient);
        var logger = new EmailSenderFunctionTests.CapturingLogger<EmailSenderFunction>();
        var function = new EmailSenderFunction(logger, deliveryLog);
        var orderId = Guid.NewGuid().ToString();
        var payload = CreatePayload(orderId);

        await function.Run(payload, ct);
        await function.Run(payload, ct);

        var sentLogs = logger.Entries
            .Where(e => e.Level == LogLevel.Information
                        && e.Message.Contains("Email sent successfully", StringComparison.Ordinal))
            .ToList();
        Assert.Single(sentLogs);

        var skippedLogs = logger.Entries
            .Where(e => e.Level == LogLevel.Information
                        && e.Message.Contains("skipping duplicate delivery", StringComparison.Ordinal))
            .ToList();
        Assert.Single(skippedLogs);

        var tableClient = tableServiceClient.GetTableClient(TableEmailDeliveryLog.TableName);
        var stored = await tableClient.GetEntityAsync<TableEntity>(
            TableEmailDeliveryLog.PartitionKey,
            orderId,
            cancellationToken: ct);
        Assert.Equal(TableEmailDeliveryLog.StatusSent, stored.Value.GetString("Status"));
        Assert.NotNull(stored.Value.GetDateTimeOffset("SentAt"));
    }

    [Fact]
    public async Task Concurrent_deliveries_for_same_order_send_exactly_once()
    {
        const int deliveryCount = 5;
        var ct = TestContext.Current.CancellationToken;
        var tableServiceClient = new TableServiceClient(_fixture.AzuriteConnectionString);
        var deliveryLog = new TableEmailDeliveryLog(tableServiceClient);
        var logger = new EmailSenderFunctionTests.CapturingLogger<EmailSenderFunction>();
        var function = new EmailSenderFunction(logger, deliveryLog);
        var orderId = Guid.NewGuid().ToString();
        var payload = CreatePayload(orderId);
        var startGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var tasks = Enumerable.Range(0, deliveryCount)
            .Select(_ => Task.Run(async () =>
            {
                await startGate.Task;
                try
                {
                    await function.Run(payload, ct);
                    return (Exception?)null;
                }
                catch (Exception ex)
                {
                    return ex;
                }
            }, ct))
            .ToArray();

        startGate.SetResult();
        var outcomes = await Task.WhenAll(tasks);

        var sentLogs = logger.Entries
            .Where(e => e.Level == LogLevel.Information
                        && e.Message.Contains("Email sent successfully", StringComparison.Ordinal))
            .ToList();
        Assert.Single(sentLogs);

        Assert.All(outcomes, ex =>
            Assert.True(
                ex is null or InvalidOperationException,
                $"Expected null (sent/skipped) or InvalidOperationException (in progress), but got {ex?.GetType().Name}: {ex?.Message}"));
        Assert.Contains(outcomes, ex => ex is null);
    }

    [Fact]
    public async Task Failed_send_releases_claim_allowing_retry_to_succeed()
    {
        var ct = TestContext.Current.CancellationToken;
        var tableServiceClient = new TableServiceClient(_fixture.AzuriteConnectionString);
        var deliveryLog = new TableEmailDeliveryLog(tableServiceClient);
        var logger = new EmailSenderFunctionTests.CapturingLogger<EmailSenderFunction>();
        var function = new FailOnceEmailSenderFunction(logger, deliveryLog);
        var orderId = Guid.NewGuid().ToString();
        var payload = CreatePayload(orderId);

        await Assert.ThrowsAsync<IOException>(() => function.Run(payload, ct));

        var errorLogs = logger.Entries.Where(e => e.Level == LogLevel.Error).ToList();
        Assert.NotEmpty(errorLogs);
        Assert.All(errorLogs, e =>
        {
            Assert.Contains(orderId, e.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("john@example.com", e.Message, StringComparison.Ordinal);
        });

        await function.Run(payload, ct);

        var sentLogs = logger.Entries
            .Where(e => e.Level == LogLevel.Information
                        && e.Message.Contains("Email sent successfully", StringComparison.Ordinal))
            .ToList();
        Assert.Single(sentLogs);

        var tableClient = tableServiceClient.GetTableClient(TableEmailDeliveryLog.TableName);
        var stored = await tableClient.GetEntityAsync<TableEntity>(
            TableEmailDeliveryLog.PartitionKey,
            orderId,
            cancellationToken: ct);
        Assert.Equal(TableEmailDeliveryLog.StatusSent, stored.Value.GetString("Status"));
    }

    [Fact]
    public async Task Stale_sending_entity_is_taken_over_and_completed()
    {
        var ct = TestContext.Current.CancellationToken;
        var tableServiceClient = new TableServiceClient(_fixture.AzuriteConnectionString);
        var tableClient = tableServiceClient.GetTableClient(TableEmailDeliveryLog.TableName);
        await tableClient.CreateIfNotExistsAsync(ct);

        var orderId = Guid.NewGuid().ToString();
        var staleEntity = new TableEntity(TableEmailDeliveryLog.PartitionKey, orderId)
        {
            { "Status", TableEmailDeliveryLog.StatusSending },
            { "LockedUntil", DateTimeOffset.UtcNow.AddMinutes(-5) }
        };
        await tableClient.AddEntityAsync(staleEntity, ct);

        var deliveryLog = new TableEmailDeliveryLog(tableServiceClient);
        var logger = new EmailSenderFunctionTests.CapturingLogger<EmailSenderFunction>();
        var function = new EmailSenderFunction(logger, deliveryLog);
        var payload = CreatePayload(orderId);

        await function.Run(payload, ct);

        var sentLogs = logger.Entries
            .Where(e => e.Level == LogLevel.Information
                        && e.Message.Contains("Email sent successfully", StringComparison.Ordinal))
            .ToList();
        Assert.Single(sentLogs);

        var stored = await tableClient.GetEntityAsync<TableEntity>(
            TableEmailDeliveryLog.PartitionKey,
            orderId,
            cancellationToken: ct);
        Assert.Equal(TableEmailDeliveryLog.StatusSent, stored.Value.GetString("Status"));
        Assert.NotNull(stored.Value.GetDateTimeOffset("SentAt"));
    }

    private static string CreatePayload(string orderId)
    {
        return JsonSerializer.Serialize(new
        {
            OrderId = orderId,
            TicketId = Guid.NewGuid(),
            UserEmail = "john@example.com",
            EventName = "Ocean Elzy Concert",
            TotalAmount = 1500.00m
        });
    }

    private sealed class FailOnceEmailSenderFunction : EmailSenderFunction
    {
        private int _attempts;

        public FailOnceEmailSenderFunction(
            ILogger<EmailSenderFunction> logger,
            IEmailDeliveryLog deliveryLog)
            : base(logger, deliveryLog)
        {
        }

        protected override Task SendEmailAsync(
            string orderId,
            string? userEmail,
            string? eventName,
            decimal totalAmount,
            CancellationToken cancellationToken)
        {
            if (Interlocked.Increment(ref _attempts) == 1)
            {
                throw new IOException("Simulated transient SMTP failure.");
            }

            return base.SendEmailAsync(orderId, userEmail, eventName, totalAmount, cancellationToken);
        }
    }
}
