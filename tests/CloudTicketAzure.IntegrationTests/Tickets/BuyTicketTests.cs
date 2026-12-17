using System.Net;
using System.Text.Json;
using CloudTicketAzure.Features.Tickets;
using CloudTicketAzure.Infrastructure.Data;
using CloudTicketAzure.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CloudTicketAzure.IntegrationTests.Tickets;

public sealed class BuyTicketTests
{
    private readonly IntegrationTestFixture _fixture;

    public BuyTicketTests(IntegrationTestFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task BuyTicket_happy_path_persists_order_ticket_and_outbox_message()
    {
        var ct = TestContext.Current.CancellationToken;
        using var client = _fixture.CreateClient();
        var ticket = await TestHelpers.CreateTicketAsync(
            _fixture.Factory.Services,
            eventName: "Happy Path Concert",
            price: 425.50m,
            cancellationToken: ct);
        var beforePurchaseUtc = DateTime.UtcNow.AddSeconds(-5);
        var idempotencyKey = Guid.NewGuid().ToString();

        using var response = await TestHelpers.PostBuyTicketAsync(
            client,
            ticket.Id,
            TestHelpers.JohnUserId,
            idempotencyKey,
            ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var rawJson = await response.Content.ReadAsStringAsync(ct);
        using var responseDoc = JsonDocument.Parse(rawJson);
        var root = responseDoc.RootElement;

        var orderId = root.GetProperty("orderId").GetGuid();
        Assert.NotEqual(Guid.Empty, orderId);
        Assert.Equal(ticket.Id, root.GetProperty("ticketId").GetGuid());
        Assert.Equal("Happy Path Concert", root.GetProperty("eventName").GetString());
        Assert.Equal(425.50m, root.GetProperty("totalAmount").GetDecimal());
        var purchaseDate = root.GetProperty("purchaseDate").GetDateTime();
        Assert.True(purchaseDate >= beforePurchaseUtc, $"Unexpected purchaseDate: {purchaseDate:O}");
        Assert.False(string.IsNullOrWhiteSpace(root.GetProperty("message").GetString()));

        using var scope = _fixture.Factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var dbOrder = await dbContext.Orders
            .AsNoTracking()
            .SingleOrDefaultAsync(o => o.Id == orderId, ct);
        Assert.NotNull(dbOrder);
        Assert.Equal(ticket.Id, dbOrder.TicketId);
        Assert.Equal(TestHelpers.JohnUserId, dbOrder.UserId);
        Assert.Equal(425.50m, dbOrder.TotalAmount);

        var dbTicket = await dbContext.Tickets
            .AsNoTracking()
            .SingleAsync(t => t.Id == ticket.Id, ct);
        Assert.True(dbTicket.IsSold);
        Assert.Equal(TestHelpers.JohnUserId, dbTicket.UserId);

        var orderIdText = orderId.ToString();
        var outboxMessages = await dbContext.OutboxMessages
            .AsNoTracking()
            .Where(m => m.Content.Contains(orderIdText))
            .ToListAsync(ct);

        var outboxMessage = Assert.Single(outboxMessages);
        Assert.Equal("TicketPurchasedEvent", outboxMessage.Type);

        using var outboxDoc = JsonDocument.Parse(outboxMessage.Content);
        var payload = outboxDoc.RootElement;
        Assert.Equal(orderId, payload.GetProperty("OrderId").GetGuid());
        Assert.Equal(ticket.Id, payload.GetProperty("TicketId").GetGuid());
        Assert.Equal(TestHelpers.JohnEmail, payload.GetProperty("UserEmail").GetString());
        Assert.Equal("Happy Path Concert", payload.GetProperty("EventName").GetString());
        Assert.Equal(425.50m, payload.GetProperty("TotalAmount").GetDecimal());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task BuyTicket_missing_or_blank_idempotency_key_returns_400_with_error(string? idempotencyKey)
    {
        var ct = TestContext.Current.CancellationToken;
        using var client = _fixture.CreateClient();
        var ticket = await TestHelpers.CreateTicketAsync(_fixture.Factory.Services, cancellationToken: ct);

        using var response = await TestHelpers.PostBuyTicketAsync(
            client,
            ticket.Id,
            TestHelpers.JohnUserId,
            idempotencyKey,
            ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);

        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        Assert.False(string.IsNullOrWhiteSpace(doc.RootElement.GetProperty("error").GetString()));

        using var scope = _fixture.Factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var dbTicket = await dbContext.Tickets.AsNoTracking().SingleAsync(t => t.Id == ticket.Id, ct);
        Assert.False(dbTicket.IsSold);
    }

    [Fact]
    public async Task BuyTicket_unknown_ticket_returns_404_with_error()
    {
        var ct = TestContext.Current.CancellationToken;
        using var client = _fixture.CreateClient();

        using var response = await TestHelpers.PostBuyTicketAsync(
            client,
            Guid.NewGuid(),
            TestHelpers.JohnUserId,
            Guid.NewGuid().ToString(),
            ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);

        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        Assert.False(string.IsNullOrWhiteSpace(doc.RootElement.GetProperty("error").GetString()));
    }

    [Fact]
    public async Task BuyTicket_unknown_user_returns_404_with_error()
    {
        var ct = TestContext.Current.CancellationToken;
        using var client = _fixture.CreateClient();
        var ticket = await TestHelpers.CreateTicketAsync(_fixture.Factory.Services, cancellationToken: ct);

        using var response = await TestHelpers.PostBuyTicketAsync(
            client,
            ticket.Id,
            Guid.NewGuid(),
            Guid.NewGuid().ToString(),
            ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);

        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        Assert.False(string.IsNullOrWhiteSpace(doc.RootElement.GetProperty("error").GetString()));

        using var scope = _fixture.Factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var dbTicket = await dbContext.Tickets.AsNoTracking().SingleAsync(t => t.Id == ticket.Id, ct);
        Assert.False(dbTicket.IsSold);
    }

    [Fact]
    public async Task BuyTicket_already_sold_ticket_with_new_key_returns_409_with_error()
    {
        var ct = TestContext.Current.CancellationToken;
        using var client = _fixture.CreateClient();
        var ticket = await TestHelpers.CreateTicketAsync(_fixture.Factory.Services, cancellationToken: ct);

        using var firstResponse = await TestHelpers.PostBuyTicketAsync(
            client,
            ticket.Id,
            TestHelpers.JohnUserId,
            Guid.NewGuid().ToString(),
            ct);
        Assert.Equal(HttpStatusCode.OK, firstResponse.StatusCode);

        using var secondResponse = await TestHelpers.PostBuyTicketAsync(
            client,
            ticket.Id,
            TestHelpers.JaneUserId,
            Guid.NewGuid().ToString(),
            ct);

        Assert.Equal(HttpStatusCode.Conflict, secondResponse.StatusCode);

        using var doc = JsonDocument.Parse(await secondResponse.Content.ReadAsStringAsync(ct));
        Assert.False(string.IsNullOrWhiteSpace(doc.RootElement.GetProperty("error").GetString()));
    }

    [Fact]
    public async Task BuyTicket_idempotent_replay_returns_identical_response_and_creates_single_order()
    {
        var ct = TestContext.Current.CancellationToken;
        using var client = _fixture.CreateClient();
        var ticket = await TestHelpers.CreateTicketAsync(_fixture.Factory.Services, price: 320.00m, cancellationToken: ct);
        var idempotencyKey = Guid.NewGuid().ToString();

        using var firstResponse = await TestHelpers.PostBuyTicketAsync(
            client,
            ticket.Id,
            TestHelpers.JohnUserId,
            idempotencyKey,
            ct);
        Assert.Equal(HttpStatusCode.OK, firstResponse.StatusCode);
        var firstBody = await firstResponse.Content.ReadAsStringAsync(ct);

        using var secondResponse = await TestHelpers.PostBuyTicketAsync(
            client,
            ticket.Id,
            TestHelpers.JohnUserId,
            idempotencyKey,
            ct);
        Assert.Equal(HttpStatusCode.OK, secondResponse.StatusCode);
        var secondBody = await secondResponse.Content.ReadAsStringAsync(ct);

        Assert.Equal(firstBody, secondBody);

        var parsed = JsonSerializer.Deserialize<BuyTicketResponse>(
            firstBody,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        Assert.NotNull(parsed);
        Assert.Equal(ticket.Id, parsed.TicketId);

        using var scope = _fixture.Factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var orderCount = await dbContext.Orders.CountAsync(o => o.TicketId == ticket.Id, ct);
        Assert.Equal(1, orderCount);
    }
}
