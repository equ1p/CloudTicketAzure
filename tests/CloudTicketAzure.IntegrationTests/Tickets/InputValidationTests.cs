using System.Net;
using System.Text;
using System.Text.Json;
using CloudTicketAzure.IntegrationTests.Infrastructure;

namespace CloudTicketAzure.IntegrationTests.Tickets;

public sealed class InputValidationTests
{
    private readonly IntegrationTestFixture _fixture;

    public InputValidationTests(IntegrationTestFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task BuyTicket_with_empty_ticketId_returns_400()
    {
        var ct = TestContext.Current.CancellationToken;
        using var client = _fixture.CreateClient();

        using var response = await TestHelpers.PostBuyTicketAsync(
            client,
            Guid.Empty,
            TestHelpers.JohnUserId,
            Guid.NewGuid().ToString(),
            ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        await AssertJsonErrorAsync(response, ct);
    }

    [Fact]
    public async Task BuyTicket_with_empty_userId_returns_400()
    {
        var ct = TestContext.Current.CancellationToken;
        using var client = _fixture.CreateClient();

        using var response = await TestHelpers.PostBuyTicketAsync(
            client,
            Guid.NewGuid(),
            Guid.Empty,
            Guid.NewGuid().ToString(),
            ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        await AssertJsonErrorAsync(response, ct);
    }

    [Fact]
    public async Task BuyTicket_with_malformed_json_returns_400_with_error()
    {
        var ct = TestContext.Current.CancellationToken;
        using var client = _fixture.CreateClient();

        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/tickets/buy")
        {
            Content = new StringContent("{not-valid-json", Encoding.UTF8, "application/json")
        };
        request.Headers.TryAddWithoutValidation("Idempotency-Key", Guid.NewGuid().ToString());

        using var response = await client.SendAsync(request, ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        await AssertJsonErrorAsync(response, ct);
    }

    [Fact]
    public async Task GetOrders_without_userId_returns_400()
    {
        var ct = TestContext.Current.CancellationToken;
        using var client = _fixture.CreateClient();

        using var response = await client.GetAsync("/api/orders", ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        await AssertJsonErrorAsync(response, ct);
    }

    [Fact]
    public async Task GetOrders_with_empty_userId_returns_400()
    {
        var ct = TestContext.Current.CancellationToken;
        using var client = _fixture.CreateClient();

        using var response = await client.GetAsync($"/api/orders?userId={Guid.Empty}", ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        await AssertJsonErrorAsync(response, ct);
    }

    [Fact]
    public async Task Unknown_api_get_route_returns_404_with_json_error()
    {
        var ct = TestContext.Current.CancellationToken;
        using var client = _fixture.CreateClient();

        using var response = await client.GetAsync("/api/unknown", ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        await AssertJsonErrorAsync(response, ct);
    }

    [Fact]
    public async Task Unknown_api_post_route_returns_404_with_json_error()
    {
        var ct = TestContext.Current.CancellationToken;
        using var client = _fixture.CreateClient();

        using var content = new StringContent("{}", Encoding.UTF8, "application/json");
        using var response = await client.PostAsync("/api/unknown", content, ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        await AssertJsonErrorAsync(response, ct);
    }

    [Fact]
    public async Task GetTickets_returns_200_json()
    {
        var ct = TestContext.Current.CancellationToken;
        using var client = _fixture.CreateClient();

        using var response = await client.GetAsync("/api/tickets", ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/my-orders")]
    [InlineData("/tickets/11111111-1111-1111-1111-111111111111")]
    public async Task Spa_routes_return_200_html(string path)
    {
        var ct = TestContext.Current.CancellationToken;
        using var client = _fixture.CreateClient();

        using var response = await client.GetAsync(path, ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/html", response.Content.Headers.ContentType?.MediaType);
    }

    private static async Task AssertJsonErrorAsync(HttpResponseMessage response, CancellationToken ct)
    {
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);

        var body = await response.Content.ReadAsStringAsync(ct);
        using var doc = JsonDocument.Parse(body);
        Assert.True(doc.RootElement.TryGetProperty("error", out var errorProp));
        Assert.Equal(JsonValueKind.String, errorProp.ValueKind);
        Assert.False(string.IsNullOrWhiteSpace(errorProp.GetString()));
    }
}
