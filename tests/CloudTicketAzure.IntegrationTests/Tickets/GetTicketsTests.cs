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
        var eventName = $"List Endpoint Event {Guid.NewGuid():N}";
        var ticket = await TestHelpers.CreateTicketAsync(
            _fixture.Factory.Services,
            eventName: eventName,
            price: 199.99m,
            cancellationToken: ct);

        using var response = await client.GetAsync($"/api/tickets?search={Uri.EscapeDataString(eventName)}", ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        var root = doc.RootElement;
        Assert.Equal(1, root.GetProperty("page").GetInt32());
        Assert.Equal(20, root.GetProperty("pageSize").GetInt32());
        Assert.Equal(1, root.GetProperty("totalCount").GetInt32());
        Assert.Equal(1, root.GetProperty("totalPages").GetInt32());

        var matching = root.GetProperty("items").EnumerateArray()
            .SingleOrDefault(e => e.GetProperty("id").GetGuid() == ticket.Id);

        Assert.Equal(JsonValueKind.Object, matching.ValueKind);
        Assert.Equal(eventName, matching.GetProperty("eventName").GetString());
        Assert.Equal(199.99m, matching.GetProperty("price").GetDecimal());
        Assert.False(matching.GetProperty("isSold").GetBoolean());
        Assert.Equal(JsonValueKind.Null, matching.GetProperty("userId").ValueKind);
    }

    [Fact]
    public async Task GetAll_default_returns_at_most_20_items_and_page_1()
    {
        var ct = TestContext.Current.CancellationToken;
        using var client = _fixture.CreateClient();

        using var response = await client.GetAsync("/api/tickets", ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        var root = doc.RootElement;
        Assert.Equal(1, root.GetProperty("page").GetInt32());
        Assert.Equal(20, root.GetProperty("pageSize").GetInt32());

        var itemCount = root.GetProperty("items").GetArrayLength();
        Assert.InRange(itemCount, 0, 20);
        Assert.True(root.GetProperty("totalCount").GetInt32() >= itemCount);
        Assert.True(root.GetProperty("totalPages").GetInt32() >= 0);
    }

    [Fact]
    public async Task GetAll_pages_and_orders_matching_tickets_without_duplicates()
    {
        var ct = TestContext.Current.CancellationToken;
        using var client = _fixture.CreateClient();
        var prefix = $"Paging-{Guid.NewGuid():N}";

        var suffixes = new[] { "E", "B", "D", "A", "C" };
        foreach (var suffix in suffixes)
        {
            await TestHelpers.CreateTicketAsync(
                _fixture.Factory.Services,
                eventName: $"{prefix}-{suffix}",
                price: 50.00m,
                cancellationToken: ct);
        }

        var collectedIds = new List<Guid>();
        var collectedNames = new List<string>();
        var expectedCounts = new[] { 2, 2, 1 };

        for (var page = 1; page <= 3; page++)
        {
            using var response = await client.GetAsync(
                $"/api/tickets?search={Uri.EscapeDataString(prefix)}&pageSize=2&page={page}",
                ct);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);

            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            var root = doc.RootElement;

            Assert.Equal(page, root.GetProperty("page").GetInt32());
            Assert.Equal(2, root.GetProperty("pageSize").GetInt32());
            Assert.Equal(5, root.GetProperty("totalCount").GetInt32());
            Assert.Equal(3, root.GetProperty("totalPages").GetInt32());

            var items = root.GetProperty("items");
            Assert.Equal(expectedCounts[page - 1], items.GetArrayLength());

            foreach (var item in items.EnumerateArray())
            {
                collectedIds.Add(item.GetProperty("id").GetGuid());
                collectedNames.Add(item.GetProperty("eventName").GetString()!);
            }
        }

        Assert.Equal(5, collectedIds.Distinct().Count());
        Assert.Equal(
            new[] { $"{prefix}-A", $"{prefix}-B", $"{prefix}-C", $"{prefix}-D", $"{prefix}-E" },
            collectedNames);
    }

    [Fact]
    public async Task GetAll_available_filter_separates_unsold_and_sold_tickets()
    {
        var ct = TestContext.Current.CancellationToken;
        using var client = _fixture.CreateClient();
        var prefix = $"Avail-{Guid.NewGuid():N}";

        var unsoldTicket = await TestHelpers.CreateTicketAsync(
            _fixture.Factory.Services,
            eventName: $"{prefix}-Unsold",
            cancellationToken: ct);
        var soldTicket = await TestHelpers.CreateTicketAsync(
            _fixture.Factory.Services,
            eventName: $"{prefix}-Sold",
            cancellationToken: ct);

        using var buyResponse = await TestHelpers.PostBuyTicketAsync(
            client,
            soldTicket.Id,
            TestHelpers.JohnUserId,
            Guid.NewGuid().ToString(),
            ct);
        Assert.Equal(HttpStatusCode.OK, buyResponse.StatusCode);

        using var availableResponse = await client.GetAsync(
            $"/api/tickets?available=true&search={Uri.EscapeDataString(prefix)}",
            ct);
        Assert.Equal(HttpStatusCode.OK, availableResponse.StatusCode);

        using (var doc = JsonDocument.Parse(await availableResponse.Content.ReadAsStringAsync(ct)))
        {
            var root = doc.RootElement;
            Assert.Equal(1, root.GetProperty("totalCount").GetInt32());
            var item = Assert.Single(root.GetProperty("items").EnumerateArray());
            Assert.Equal(unsoldTicket.Id, item.GetProperty("id").GetGuid());
            Assert.False(item.GetProperty("isSold").GetBoolean());
        }

        using var soldResponse = await client.GetAsync(
            $"/api/tickets?available=false&search={Uri.EscapeDataString(prefix)}",
            ct);
        Assert.Equal(HttpStatusCode.OK, soldResponse.StatusCode);

        using (var doc = JsonDocument.Parse(await soldResponse.Content.ReadAsStringAsync(ct)))
        {
            var root = doc.RootElement;
            Assert.Equal(1, root.GetProperty("totalCount").GetInt32());
            var item = Assert.Single(root.GetProperty("items").EnumerateArray());
            Assert.Equal(soldTicket.Id, item.GetProperty("id").GetGuid());
            Assert.True(item.GetProperty("isSold").GetBoolean());
        }
    }

    [Fact]
    public async Task GetAll_search_is_case_insensitive_and_escapes_like_wildcards()
    {
        var ct = TestContext.Current.CancellationToken;
        using var client = _fixture.CreateClient();
        var token = Guid.NewGuid().ToString("N");

        var literalTicket = await TestHelpers.CreateTicketAsync(
            _fixture.Factory.Services,
            eventName: $"Wildcard-{token}-100%_Off[VIP]",
            cancellationToken: ct);
        await TestHelpers.CreateTicketAsync(
            _fixture.Factory.Services,
            eventName: $"Wildcard-{token}-100XYZOffAVIP",
            cancellationToken: ct);

        var search = $"wildcard-{token}-100%_off[vip]";
        using var response = await client.GetAsync(
            $"/api/tickets?search={Uri.EscapeDataString(search)}",
            ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        var root = doc.RootElement;
        Assert.Equal(1, root.GetProperty("totalCount").GetInt32());
        var item = Assert.Single(root.GetProperty("items").EnumerateArray());
        Assert.Equal(literalTicket.Id, item.GetProperty("id").GetGuid());
    }

    [Theory]
    [InlineData("pageSize=0")]
    [InlineData("pageSize=101")]
    [InlineData("page=0")]
    [InlineData("page=-1")]
    public async Task GetAll_invalid_paging_returns_400_with_error(string query)
    {
        var ct = TestContext.Current.CancellationToken;
        using var client = _fixture.CreateClient();

        using var response = await client.GetAsync($"/api/tickets?{query}", ct);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);

        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        Assert.False(string.IsNullOrWhiteSpace(doc.RootElement.GetProperty("error").GetString()));
    }

    [Fact]
    public async Task GetAll_search_over_100_chars_returns_400_with_error()
    {
        var ct = TestContext.Current.CancellationToken;
        using var client = _fixture.CreateClient();
        var longSearch = new string('a', 101);

        using var response = await client.GetAsync($"/api/tickets?search={longSearch}", ct);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);

        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        Assert.False(string.IsNullOrWhiteSpace(doc.RootElement.GetProperty("error").GetString()));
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
