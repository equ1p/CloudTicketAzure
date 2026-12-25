using System.Text.Json;
using CloudTicketAzure.Core.Entities;
using CloudTicketAzure.Infrastructure.Data;
using CloudTicketAzure.Infrastructure.Services;
using CloudTicketAzure.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CloudTicketAzure.IntegrationTests.Outbox;

public sealed class OutboxConcurrentProcessorsTests
{
    private readonly IntegrationTestFixture _fixture;

    public OutboxConcurrentProcessorsTests(IntegrationTestFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task Two_concurrent_OutboxProcessors_publish_each_message_exactly_once()
    {
        const int messageCount = 300;
        var ct = TestContext.Current.CancellationToken;
        var runId = Guid.NewGuid().ToString("N");
        var runPrefix = $"concurrent-{runId}-";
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
        using var secondProcessor = ActivatorUtilities.CreateInstance<OutboxProcessor>(_fixture.Factory.Services);
        var secondProcessorStarted = false;

        try
        {
            using (var insertScope = _fixture.Factory.Services.CreateScope())
            {
                var dbContext = insertScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                dbContext.OutboxMessages.AddRange(outboxRows);
                await dbContext.SaveChangesAsync(ct);
            }

            // Wait until the fixture's processor wakes up and begins draining this batch so
            // both processors actively compete on the same backlog.
            var fixtureStartedDraining = await TestHelpers.WaitUntilAsync(
                () => Task.FromResult(_fixture.Publisher.CountMessagesContaining(runPrefix) > 0),
                TimeSpan.FromSeconds(15),
                TimeSpan.FromMilliseconds(20),
                ct);
            Assert.True(fixtureStartedDraining, "Expected the fixture OutboxProcessor to begin draining the backlog.");

            await secondProcessor.StartAsync(ct);
            secondProcessorStarted = true;

            var allProcessed = await TestHelpers.WaitUntilAsync(async () =>
            {
                using var scope = _fixture.Factory.Services.CreateScope();
                var dbContext = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                var processedCount = await dbContext.OutboxMessages
                    .AsNoTracking()
                    .CountAsync(m => messageIds.Contains(m.Id) && m.ProcessedOn != null, ct);

                return processedCount == messageCount;
            }, TimeSpan.FromSeconds(30), TimeSpan.FromMilliseconds(200), ct);

            Assert.True(allProcessed, $"Expected all {messageCount} outbox messages to be processed within 30 seconds.");

            foreach (var (id, marker) in expectedMessages)
            {
                Assert.Equal(1, _fixture.Publisher.CountMessagesContaining(marker));
                var published = Assert.Single(_fixture.Publisher.GetMessagesContaining(marker));
                Assert.Equal(id, published.MessageId);
            }
        }
        finally
        {
            if (secondProcessorStarted)
            {
                await secondProcessor.StopAsync(CancellationToken.None);
            }

            using var cleanupScope = _fixture.Factory.Services.CreateScope();
            var cleanupDb = cleanupScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await cleanupDb.OutboxMessages
                .Where(m => messageIds.Contains(m.Id))
                .ExecuteDeleteAsync(CancellationToken.None);
        }
    }
}
