using System.Net;
using System.Net.Http.Json;
using CloudTicketAzure.Features.Tickets;
using CloudTicketAzure.IntegrationTests.Infrastructure;

namespace CloudTicketAzure.IntegrationTests.KnownDefects;

// Known defect D3: Reusing an Idempotency-Key with a different ticketId returns the first purchase's cached response instead of rejecting the mismatched payload.
[Trait("Category", "KnownDefect")]
public sealed class DefectD3KeyReuseDifferentPayloadTests
{
    private readonly IntegrationTestFixture _fixture;

    public DefectD3KeyReuseDifferentPayloadTests(IntegrationTestFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task Reusing_idempotency_key_with_different_ticketId_does_not_return_first_tickets_cached_response()
    {
        var ct = TestContext.Current.CancellationToken;
        using var client = _fixture.CreateClient();
        var firstTicket = await TestHelpers.CreateTicketAsync(
            _fixture.Factory.Services,
            eventName: "First Ticket",
            price: 100.00m,
            cancellationToken: ct);
        var secondTicket = await TestHelpers.CreateTicketAsync(
            _fixture.Factory.Services,
            eventName: "Second Ticket",
            price: 200.00m,
            cancellationToken: ct);
        var reusedKey = Guid.NewGuid().ToString();

        using var firstResponse = await TestHelpers.PostBuyTicketAsync(
            client,
            firstTicket.Id,
            TestHelpers.JohnUserId,
            reusedKey,
            ct);
        Assert.Equal(HttpStatusCode.OK, firstResponse.StatusCode);

        var firstBody = await firstResponse.Content.ReadFromJsonAsync<BuyTicketResponse>(cancellationToken: ct);
        Assert.NotNull(firstBody);
        Assert.Equal(firstTicket.Id, firstBody.TicketId);

        using var secondResponse = await TestHelpers.PostBuyTicketAsync(
            client,
            secondTicket.Id,
            TestHelpers.JohnUserId,
            reusedKey,
            ct);

        var statusCode = (int)secondResponse.StatusCode;
        var isClientError = statusCode is >= 400 and < 500;
        if (!isClientError)
        {
            var secondBody = await secondResponse.Content.ReadFromJsonAsync<BuyTicketResponse>(cancellationToken: ct);
            Assert.True(
                secondBody is not null && secondBody.TicketId == secondTicket.Id,
                $"Defect D3: Reusing Idempotency-Key with a different ticketId ({secondTicket.Id}) returned HTTP {statusCode} " +
                $"with the first ticket's cached body (ticketId={secondBody?.TicketId}, orderId={secondBody?.OrderId}) instead of a 4xx error.");
        }
    }
}
