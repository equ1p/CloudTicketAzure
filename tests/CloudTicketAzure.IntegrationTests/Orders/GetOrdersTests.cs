using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CloudTicketAzure.Features.Tickets;
using CloudTicketAzure.IntegrationTests.Infrastructure;

namespace CloudTicketAzure.IntegrationTests.Orders;

public sealed class GetOrdersTests
{
    private readonly IntegrationTestFixture _fixture;

    public GetOrdersTests(IntegrationTestFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task GetByUser_returns_users_orders_newest_first()
    {
        var ct = TestContext.Current.CancellationToken;
        using var client = _fixture.CreateClient();
        var user = await TestHelpers.CreateUserAsync(_fixture.Factory.Services, cancellationToken: ct);
        var firstTicket = await TestHelpers.CreateTicketAsync(
            _fixture.Factory.Services,
            eventName: "First Ordered Event",
            price: 110.00m,
            cancellationToken: ct);
        var secondTicket = await TestHelpers.CreateTicketAsync(
            _fixture.Factory.Services,
            eventName: "Second Ordered Event",
            price: 220.00m,
            cancellationToken: ct);

        using var firstBuyResponse = await TestHelpers.PostBuyTicketAsync(
            client,
            firstTicket.Id,
            user.Id,
            Guid.NewGuid().ToString(),
            ct);
        Assert.Equal(HttpStatusCode.OK, firstBuyResponse.StatusCode);
        var firstOrder = await firstBuyResponse.Content.ReadFromJsonAsync<BuyTicketResponse>(cancellationToken: ct);
        Assert.NotNull(firstOrder);

        // Ensure a distinct PurchaseDate timestamp for deterministic descending ordering.
        await Task.Delay(TimeSpan.FromMilliseconds(50), ct);

        using var secondBuyResponse = await TestHelpers.PostBuyTicketAsync(
            client,
            secondTicket.Id,
            user.Id,
            Guid.NewGuid().ToString(),
            ct);
        Assert.Equal(HttpStatusCode.OK, secondBuyResponse.StatusCode);
        var secondOrder = await secondBuyResponse.Content.ReadFromJsonAsync<BuyTicketResponse>(cancellationToken: ct);
        Assert.NotNull(secondOrder);

        using var response = await client.GetAsync($"/api/orders?userId={user.Id}", ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        var orders = doc.RootElement.EnumerateArray().ToList();

        Assert.Equal(2, orders.Count);
        Assert.Equal(secondOrder.OrderId, orders[0].GetProperty("id").GetGuid());
        Assert.Equal(secondTicket.Id, orders[0].GetProperty("ticketId").GetGuid());
        Assert.Equal(220.00m, orders[0].GetProperty("totalAmount").GetDecimal());
        Assert.Equal("Second Ordered Event", orders[0].GetProperty("eventName").GetString());

        Assert.Equal(firstOrder.OrderId, orders[1].GetProperty("id").GetGuid());
        Assert.Equal(firstTicket.Id, orders[1].GetProperty("ticketId").GetGuid());
        Assert.Equal(110.00m, orders[1].GetProperty("totalAmount").GetDecimal());
        Assert.Equal("First Ordered Event", orders[1].GetProperty("eventName").GetString());

        Assert.True(
            orders[0].GetProperty("purchaseDate").GetDateTime()
            >= orders[1].GetProperty("purchaseDate").GetDateTime());
    }
}
