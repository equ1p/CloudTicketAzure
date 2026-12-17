using System.Net;
using System.Text.Json;
using CloudTicketAzure.IntegrationTests.Infrastructure;

namespace CloudTicketAzure.IntegrationTests.Tickets;

public sealed class GetTicketsTests
{
    private readonly IntegrationTestFixture _fixture;

    public GetTicketsTests(IntegrationTestFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task GetAll_includes_created_ticket()
    {
        var ct = TestContext.Current.CancellationToken;
        using var client = _fixture.CreateClient();
        var ticket = await TestHelpers.CreateTicketAsync(
            _fixture.Factory.Services,
            eventName: "List Endpoint Event",
            price: 199.99m,
            cancellationToken: ct);

        using var response = await client.GetAsync("/api/tickets", ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        var matching = doc.RootElement.EnumerateArray()
            .SingleOrDefault(e => e.GetProperty("id").GetGuid() == ticket.Id);

        Assert.Equal(JsonValueKind.Object, matching.ValueKind);
        Assert.Equal("List Endpoint Event", matching.GetProperty("eventName").GetString());
        Assert.Equal(199.99m, matching.GetProperty("price").GetDecimal());
        Assert.False(matching.GetProperty("isSold").GetBoolean());
        Assert.Equal(JsonValueKind.Null, matching.GetProperty("userId").ValueKind);
    }

    [Fact]
    public async Task GetById_after_purchase_returns_buyerName()
    {
        var ct = TestContext.Current.CancellationToken;
        using var client = _fixture.CreateClient();
        var ticket = await TestHelpers.CreateTicketAsync(
            _fixture.Factory.Services,
            eventName: "Detail After Purchase Event",
            price: 350.00m,
            cancellationToken: ct);

        using var buyResponse = await TestHelpers.PostBuyTicketAsync(
            client,
            ticket.Id,
            TestHelpers.JaneUserId,
            Guid.NewGuid().ToString(),
            ct);
        Assert.Equal(HttpStatusCode.OK, buyResponse.StatusCode);

        using var getResponse = await client.GetAsync($"/api/tickets/{ticket.Id}", ct);
        Assert.Equal(HttpStatusCode.OK, getResponse.StatusCode);

        using var doc = JsonDocument.Parse(await getResponse.Content.ReadAsStringAsync(ct));
        var root = doc.RootElement;
        Assert.Equal(ticket.Id, root.GetProperty("id").GetGuid());
        Assert.Equal("Detail After Purchase Event", root.GetProperty("eventName").GetString());
        Assert.Equal(350.00m, root.GetProperty("price").GetDecimal());
        Assert.True(root.GetProperty("isSold").GetBoolean());
        Assert.Equal(TestHelpers.JaneName, root.GetProperty("buyerName").GetString());
    }

    [Fact]
    public async Task GetById_unknown_id_returns_404_with_error()
    {
        var ct = TestContext.Current.CancellationToken;
        using var client = _fixture.CreateClient();

        using var response = await client.GetAsync($"/api/tickets/{Guid.NewGuid()}", ct);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);

        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        Assert.False(string.IsNullOrWhiteSpace(doc.RootElement.GetProperty("error").GetString()));
    }
}
