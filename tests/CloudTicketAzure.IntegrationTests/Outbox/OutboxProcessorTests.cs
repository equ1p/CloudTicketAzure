using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CloudTicketAzure.Features.Tickets;
using CloudTicketAzure.Infrastructure.Data;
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
}
