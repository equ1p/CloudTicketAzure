using System.Text.Json;
using CloudTicketAzure.Core.Entities;
using CloudTicketAzure.Infrastructure.Data;
using CloudTicketAzure.Infrastructure.Data.Configurations;
using CloudTicketAzure.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CloudTicketAzure.IntegrationTests.Outbox;

public sealed class OutboxLongErrorTests
{
    private readonly IntegrationTestFixture _fixture;

    public OutboxLongErrorTests(IntegrationTestFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task Outbox_message_with_error_over_2000_chars_does_not_block_or_republish_healthy_message_in_same_batch()
    {
        var ct = TestContext.Current.CancellationToken;
        var badMessageId = Guid.NewGuid();
        var goodMessageId = Guid.NewGuid();
        var badMarker = $"d4-bad-{badMessageId:N}";
        var goodMarker = $"d4-good-{goodMessageId:N}";
        var longErrorMessage = new string('E', 2500);

        using var failureRule = _fixture.Publisher.FailAlways(
            (body, _) => body.Contains(badMarker, StringComparison.Ordinal),
            longErrorMessage);

        try
        {
            var occurredOn = DateTime.UtcNow;
            using (var insertScope = _fixture.Factory.Services.CreateScope())
            {
                var dbContext = insertScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                dbContext.OutboxMessages.AddRange(
                    new OutboxMessage
                    {
                        Id = badMessageId,
                        Type = "TicketPurchasedEvent",
                        Content = JsonSerializer.Serialize(new { Marker = badMarker }),
                        OccurredOn = occurredOn
                    },
                    new OutboxMessage
                    {
                        Id = goodMessageId,
                        Type = "TicketPurchasedEvent",
                        Content = JsonSerializer.Serialize(new { Marker = goodMarker }),
                        OccurredOn = occurredOn.AddMilliseconds(1)
                    });
                await dbContext.SaveChangesAsync(ct);
            }

            // Wait until either the healthy message is persisted as processed OR it has already been re-published across polls.
            await TestHelpers.WaitUntilAsync(async () =>
            {
                if (_fixture.Publisher.CountMessagesContaining(goodMarker) >= 2)
                    return true;

                using var scope = _fixture.Factory.Services.CreateScope();
                var dbContext = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                var good = await dbContext.OutboxMessages
                    .AsNoTracking()
                    .SingleOrDefaultAsync(m => m.Id == goodMessageId, ct);

                return good?.ProcessedOn is not null;
            }, TimeSpan.FromSeconds(18), TimeSpan.FromMilliseconds(250), ct);

            using var verifyScope = _fixture.Factory.Services.CreateScope();
            var verifyDb = verifyScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var goodMessage = await verifyDb.OutboxMessages
                .AsNoTracking()
                .SingleAsync(m => m.Id == goodMessageId, ct);
            var badMessage = await verifyDb.OutboxMessages
                .AsNoTracking()
                .SingleAsync(m => m.Id == badMessageId, ct);
            var publishCount = _fixture.Publisher.CountMessagesContaining(goodMarker);

            Assert.True(
                goodMessage.ProcessedOn is not null && publishCount == 1,
                $"Expected healthy outbox message to have ProcessedOn set and be published exactly once, " +
                $"but ProcessedOn={goodMessage.ProcessedOn?.ToString("O") ?? "null"} and publishCount={publishCount}.");

            Assert.Null(badMessage.ProcessedOn);
            Assert.NotNull(badMessage.Error);
            Assert.Equal(OutboxMessageConfiguration.ErrorMaxLength, badMessage.Error.Length);
            Assert.True(
                badMessage.AttemptCount >= 1,
                $"Expected failing outbox message to have AttemptCount >= 1, but was {badMessage.AttemptCount}.");
        }
        finally
        {
            using var cleanupScope = _fixture.Factory.Services.CreateScope();
            var cleanupDb = cleanupScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await cleanupDb.OutboxMessages
                .Where(m => m.Id == badMessageId || m.Id == goodMessageId)
                .ExecuteDeleteAsync(CancellationToken.None);
        }
    }
}
