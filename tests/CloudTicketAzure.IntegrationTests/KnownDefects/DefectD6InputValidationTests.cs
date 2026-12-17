using System.Net;
using CloudTicketAzure.IntegrationTests.Infrastructure;

namespace CloudTicketAzure.IntegrationTests.KnownDefects;

// Known defect D6: Missing input validation allows Guid.Empty ticketId on POST /api/tickets/buy (404 instead of 400) and missing userId on GET /api/orders (200 instead of 400).
[Trait("Category", "KnownDefect")]
public sealed class DefectD6InputValidationTests
{
    private readonly IntegrationTestFixture _fixture;

    public DefectD6InputValidationTests(IntegrationTestFixture fixture)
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

        Assert.True(
            response.StatusCode == HttpStatusCode.BadRequest,
            $"Defect D6: Expected 400 Bad Request for ticketId=Guid.Empty, but got {(int)response.StatusCode} ({response.StatusCode}).");
    }

    [Fact]
    public async Task GetOrders_without_userId_returns_400()
    {
        var ct = TestContext.Current.CancellationToken;
        using var client = _fixture.CreateClient();

        using var response = await client.GetAsync("/api/orders", ct);

        Assert.True(
            response.StatusCode == HttpStatusCode.BadRequest,
            $"Defect D6: Expected 400 Bad Request when userId query parameter is omitted, but got {(int)response.StatusCode} ({response.StatusCode}).");
    }
}
