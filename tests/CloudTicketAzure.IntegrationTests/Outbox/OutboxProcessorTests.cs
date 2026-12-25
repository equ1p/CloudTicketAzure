using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CloudTicketAzure.Core.Entities;
using CloudTicketAzure.Features.Tickets;
using CloudTicketAzure.Infrastructure.Data;
using CloudTicketAzure.Infrastructure.Services;
using CloudTicketAzure.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CloudTicketAzure.IntegrationTests.Outbox;

public sealed class OutboxProcessorTests
{
    private readonly IntegrationTestFixture _fixture;

    public OutboxProcessorTests(IntegrationTestFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task OutboxProcessor_publishes_message_and_sets_ProcessedOn_after_purchase()
    {
        var ct = TestContext.Current.CancellationToken;
        using var client = _fixture.CreateClient();
        var ticket = await TestHelpers.CreateTicketAsync(
            _fixture.Factory.Services,
            eventName: "Outbox Delivery Event",
            price: 640.00m,
            cancellationToken: ct);

        using var buyResponse = await TestHelpers.PostBuyTicketAsync(
            client,
            ticket.Id,
            TestHelpers.JohnUserId,
            Guid.NewGuid().ToString(),
            ct);
        Assert.Equal(HttpStatusCode.OK, buyResponse.StatusCode);

        var purchase = await buyResponse.Content.ReadFromJsonAsync<BuyTicketResponse>(cancellationToken: ct);
        Assert.NotNull(purchase);
        var orderIdText = purchase.OrderId.ToString();

        var processed = await TestHelpers.WaitUntilAsync(async () =>
        {
            if (_fixture.Publisher.CountMessagesContaining(orderIdText) == 0)
                return false;

            using var scope = _fixture.Factory.Services.CreateScope();
            var dbContext = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var message = await dbContext.OutboxMessages
                .AsNoTracking()
                .SingleOrDefaultAsync(m => m.Content.Contains(orderIdText), ct);

            return message?.ProcessedOn is not null;
        }, TimeSpan.FromSeconds(20), cancellationToken: ct);

        Assert.True(processed, $"Outbox message for order {purchase.OrderId} was not processed within timeout.");

        var published = Assert.Single(_fixture.Publisher.GetMessagesContaining(orderIdText));
        Assert.Equal("TicketPurchasedEvent", published.MessageType);

        using var payloadDoc = JsonDocument.Parse(published.MessageBody);
        var root = payloadDoc.RootElement;
        Assert.Equal(purchase.OrderId, root.GetProperty("OrderId").GetGuid());
        Assert.Equal(ticket.Id, root.GetProperty("TicketId").GetGuid());
        Assert.Equal(TestHelpers.JohnEmail, root.GetProperty("UserEmail").GetString());
        Assert.Equal("Outbox Delivery Event", root.GetProperty("EventName").GetString());
        Assert.Equal(640.00m, root.GetProperty("TotalAmount").GetDecimal());

        using var verifyScope = _fixture.Factory.Services.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var dbMessage = await verifyDb.OutboxMessages
            .AsNoTracking()
            .SingleAsync(m => m.Content.Contains(orderIdText), ct);
        Assert.Equal(dbMessage.Id, published.MessageId);
        Assert.NotNull(dbMessage.ProcessedOn);
        Assert.Null(dbMessage.Error);
    }

    [Fact]
    public async Task OutboxProcessor_records_error_on_transient_failure_then_retries_and_succeeds()
    {
        const string transientError = "Simulated transient Service Bus failure";
        var ct = TestContext.Current.CancellationToken;
        using var client = _fixture.CreateClient();
        var ticket = await TestHelpers.CreateTicketAsync(
            _fixture.Factory.Services,
            eventName: "Outbox Retry Event",
            price: 510.00m,
            cancellationToken: ct);
        var ticketIdText = ticket.Id.ToString();

        using var failureRule = _fixture.Publisher.FailOnce(
            (body, _) => body.Contains(ticketIdText, StringComparison.Ordinal),
            transientError);

        using var buyResponse = await TestHelpers.PostBuyTicketAsync(
            client,
            ticket.Id,
            TestHelpers.JohnUserId,
            Guid.NewGuid().ToString(),
            ct);
        Assert.Equal(HttpStatusCode.OK, buyResponse.StatusCode);

        var purchase = await buyResponse.Content.ReadFromJsonAsync<BuyTicketResponse>(cancellationToken: ct);
        Assert.NotNull(purchase);
        var orderIdText = purchase.OrderId.ToString();

        var errorRecorded = await TestHelpers.WaitUntilAsync(async () =>
        {
            using var scope = _fixture.Factory.Services.CreateScope();
            var dbContext = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var message = await dbContext.OutboxMessages
                .AsNoTracking()
                .SingleOrDefaultAsync(m => m.Content.Contains(orderIdText), ct);

            return message is not null
                   && message.ProcessedOn is null
                   && message.Error == transientError;
        }, TimeSpan.FromSeconds(20), TimeSpan.FromMilliseconds(150), ct);

        Assert.True(errorRecorded, $"Expected outbox message for order {purchase.OrderId} to record transient Error before retry.");

        var eventuallyProcessed = await TestHelpers.WaitUntilAsync(async () =>
        {
            if (_fixture.Publisher.CountMessagesContaining(orderIdText) == 0)
                return false;

            using var scope = _fixture.Factory.Services.CreateScope();
            var dbContext = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var message = await dbContext.OutboxMessages
                .AsNoTracking()
                .SingleOrDefaultAsync(m => m.Content.Contains(orderIdText), ct);

            return message?.ProcessedOn is not null;
        }, TimeSpan.FromSeconds(20), TimeSpan.FromMilliseconds(200), ct);

        Assert.True(eventuallyProcessed, $"Outbox message for order {purchase.OrderId} was not published on retry within timeout.");

        var published = Assert.Single(_fixture.Publisher.GetMessagesContaining(orderIdText));
        Assert.Equal("TicketPurchasedEvent", published.MessageType);

        using var verifyScope = _fixture.Factory.Services.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var dbMessage = await verifyDb.OutboxMessages
            .AsNoTracking()
            .SingleAsync(m => m.Content.Contains(orderIdText), ct);
        Assert.NotNull(dbMessage.ProcessedOn);
        Assert.Null(dbMessage.Error);
    }

    [Fact]
    public async Task OutboxProcessor_drains_200_message_backlog_within_15_seconds()
    {
        const int messageCount = 200;
        var ct = TestContext.Current.CancellationToken;
        var runId = Guid.NewGuid().ToString("N");
        var runPrefix = $"drain-{runId}-";
        var baseOccurredOn = DateTime.UtcNow;

        var expectedMessages = new List<(Guid Id, string Marker)>(messageCount);
        var outboxRows = new List<OutboxMessage>(messageCount);
        for (var i = 0; i < messageCount; i++)
        {
            var id = Guid.NewGuid();
            var marker = $"{runPrefix}{i:D3}";
            expectedMessages.Add((id, marker));
            outboxRows.Add(new OutboxMessage
            {
                Id = id,
                Type = "TicketPurchasedEvent",
                Content = JsonSerializer.Serialize(new { Marker = marker }),
                OccurredOn = baseOccurredOn.AddTicks(i)
            });
        }

        var messageIds = expectedMessages.Select(x => x.Id).ToArray();

        try
        {
            using (var insertScope = _fixture.Factory.Services.CreateScope())
            {
                var dbContext = insertScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                dbContext.OutboxMessages.AddRange(outboxRows);
                await dbContext.SaveChangesAsync(ct);
            }

            var allProcessed = await TestHelpers.WaitUntilAsync(async () =>
            {
                using var scope = _fixture.Factory.Services.CreateScope();
                var dbContext = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                var processedCount = await dbContext.OutboxMessages
                    .AsNoTracking()
                    .CountAsync(m => messageIds.Contains(m.Id) && m.ProcessedOn != null, ct);

                return processedCount == messageCount;
            }, TimeSpan.FromSeconds(15), TimeSpan.FromMilliseconds(200), ct);

            Assert.True(allProcessed, $"Expected all {messageCount} outbox messages to drain within 15 seconds.");

            var publishedForRun = _fixture.Publisher.GetMessagesContaining(runPrefix);
            Assert.Equal(messageCount, publishedForRun.Count);

            foreach (var (id, marker) in expectedMessages)
            {
                var published = Assert.Single(
                    publishedForRun,
                    m => m.MessageBody.Contains(marker, StringComparison.Ordinal));
                Assert.Equal(id, published.MessageId);
            }
        }
        finally
        {
            using var cleanupScope = _fixture.Factory.Services.CreateScope();
            var cleanupDb = cleanupScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await cleanupDb.OutboxMessages
                .Where(m => messageIds.Contains(m.Id))
                .ExecuteDeleteAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task OutboxProcessor_stops_retrying_after_MaxAttempts()
    {
        var ct = TestContext.Current.CancellationToken;
        var messageId = Guid.NewGuid();
        var marker = $"max-attempts-{messageId:N}";
        var attemptCalls = 0;

        using var failureRule = _fixture.Publisher.AddFailureRule(
            (body, _) => body.Contains(marker, StringComparison.Ordinal),
            () =>
            {
                Interlocked.Increment(ref attemptCalls);
                return new InvalidOperationException("Simulated permanent Service Bus failure");
            },
            maxFailures: int.MaxValue);

        try
        {
            using (var insertScope = _fixture.Factory.Services.CreateScope())
            {
                var dbContext = insertScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                dbContext.OutboxMessages.Add(new OutboxMessage
                {
                    Id = messageId,
                    Type = "TicketPurchasedEvent",
                    Content = JsonSerializer.Serialize(new { Marker = marker }),
                    OccurredOn = DateTime.UtcNow,
                    AttemptCount = OutboxProcessor.MaxAttempts - 1,
                    NextAttemptAt = null
                });
                await dbContext.SaveChangesAsync(ct);
            }

            var reachedMaxAttempts = await TestHelpers.WaitUntilAsync(async () =>
            {
                using var scope = _fixture.Factory.Services.CreateScope();
                var dbContext = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                var message = await dbContext.OutboxMessages
                    .AsNoTracking()
                    .SingleOrDefaultAsync(m => m.Id == messageId, ct);

                return message is not null && message.AttemptCount >= OutboxProcessor.MaxAttempts;
            }, TimeSpan.FromSeconds(15), TimeSpan.FromMilliseconds(200), ct);

            Assert.True(reachedMaxAttempts, $"Expected outbox message {messageId} to reach MaxAttempts within timeout.");

            await Task.Delay(TimeSpan.FromSeconds(7), ct);

            Assert.Equal(1, Volatile.Read(ref attemptCalls));
            Assert.Equal(0, _fixture.Publisher.CountMessagesContaining(marker));

            using var verifyScope = _fixture.Factory.Services.CreateScope();
            var verifyDb = verifyScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var dbMessage = await verifyDb.OutboxMessages
                .AsNoTracking()
                .SingleAsync(m => m.Id == messageId, ct);

            Assert.Equal(OutboxProcessor.MaxAttempts, dbMessage.AttemptCount);
            Assert.Null(dbMessage.ProcessedOn);
        }
        finally
        {
            using var cleanupScope = _fixture.Factory.Services.CreateScope();
            var cleanupDb = cleanupScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await cleanupDb.OutboxMessages
                .Where(m => m.Id == messageId)
                .ExecuteDeleteAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task OutboxProcessor_retries_expired_claim_lease_and_skips_active_claim_lease()
    {
        var ct = TestContext.Current.CancellationToken;
        var expiredLeaseId = Guid.NewGuid();
        var activeLeaseId = Guid.NewGuid();
        var expiredMarker = $"lease-expired-{expiredLeaseId:N}";
        var activeMarker = $"lease-active-{activeLeaseId:N}";
        var now = DateTime.UtcNow;

        try
        {
            using (var insertScope = _fixture.Factory.Services.CreateScope())
            {
                var dbContext = insertScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                dbContext.OutboxMessages.AddRange(
                    new OutboxMessage
                    {
                        Id = expiredLeaseId,
                        Type = "TicketPurchasedEvent",
                        Content = JsonSerializer.Serialize(new { Marker = expiredMarker }),
                        OccurredOn = now.AddMinutes(-2),
                        AttemptCount = 0,
                        NextAttemptAt = now.AddSeconds(-1)
                    },
                    new OutboxMessage
                    {
                        Id = activeLeaseId,
                        Type = "TicketPurchasedEvent",
                        Content = JsonSerializer.Serialize(new { Marker = activeMarker }),
                        OccurredOn = now,
                        AttemptCount = 0,
                        NextAttemptAt = now.AddMinutes(2)
                    });
                await dbContext.SaveChangesAsync(ct);
            }

            var expiredProcessed = await TestHelpers.WaitUntilAsync(async () =>
            {
                if (_fixture.Publisher.CountMessagesContaining(expiredMarker) == 0)
                    return false;

                using var scope = _fixture.Factory.Services.CreateScope();
                var dbContext = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                var message = await dbContext.OutboxMessages
                    .AsNoTracking()
                    .SingleOrDefaultAsync(m => m.Id == expiredLeaseId, ct);

                return message?.ProcessedOn is not null;
            }, TimeSpan.FromSeconds(15), TimeSpan.FromMilliseconds(200), ct);

            Assert.True(expiredProcessed, $"Expected expired-lease outbox message {expiredLeaseId} to be processed within timeout.");

            await Task.Delay(TimeSpan.FromSeconds(7), ct);

            var publishedExpired = Assert.Single(_fixture.Publisher.GetMessagesContaining(expiredMarker));
            Assert.Equal(expiredLeaseId, publishedExpired.MessageId);
            Assert.Equal(0, _fixture.Publisher.CountMessagesContaining(activeMarker));

            using var verifyScope = _fixture.Factory.Services.CreateScope();
            var verifyDb = verifyScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

            var expiredDb = await verifyDb.OutboxMessages
                .AsNoTracking()
                .SingleAsync(m => m.Id == expiredLeaseId, ct);
            Assert.NotNull(expiredDb.ProcessedOn);
            Assert.Null(expiredDb.NextAttemptAt);
            Assert.Null(expiredDb.Error);

            var activeDb = await verifyDb.OutboxMessages
                .AsNoTracking()
                .SingleAsync(m => m.Id == activeLeaseId, ct);
            Assert.Null(activeDb.ProcessedOn);
            Assert.Equal(0, activeDb.AttemptCount);
            Assert.NotNull(activeDb.NextAttemptAt);
        }
        finally
        {
            using var cleanupScope = _fixture.Factory.Services.CreateScope();
            var cleanupDb = cleanupScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await cleanupDb.OutboxMessages
                .Where(m => m.Id == expiredLeaseId || m.Id == activeLeaseId)
                .ExecuteDeleteAsync(CancellationToken.None);
        }
    }
}
