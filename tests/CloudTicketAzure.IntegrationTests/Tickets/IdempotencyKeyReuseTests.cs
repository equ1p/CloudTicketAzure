using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Azure.Data.Tables;
using CloudTicketAzure.Features.Tickets;
using CloudTicketAzure.Infrastructure.Data;
using CloudTicketAzure.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CloudTicketAzure.IntegrationTests.Tickets;

public sealed class IdempotencyKeyReuseTests
{
    private readonly IntegrationTestFixture _fixture;

    public IdempotencyKeyReuseTests(IntegrationTestFixture fixture)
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

        Assert.Equal(HttpStatusCode.UnprocessableEntity, secondResponse.StatusCode);

        using var errorDoc = JsonDocument.Parse(await secondResponse.Content.ReadAsStringAsync(ct));
        Assert.False(string.IsNullOrWhiteSpace(errorDoc.RootElement.GetProperty("error").GetString()));

        using var scope = _fixture.Factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var secondTicketOrderExists = await dbContext.Orders
            .AsNoTracking()
            .AnyAsync(o => o.TicketId == secondTicket.Id, ct);
        Assert.False(secondTicketOrderExists);
    }

    [Fact]
    public async Task BuyTicket_non_2xx_releases_key_allowing_retry_with_different_payload()
    {
        var ct = TestContext.Current.CancellationToken;
        using var client = _fixture.CreateClient();
        var idempotencyKey = Guid.NewGuid().ToString();

        using var firstResponse = await TestHelpers.PostBuyTicketAsync(
            client,
            Guid.NewGuid(),
            TestHelpers.JohnUserId,
            idempotencyKey,
            ct);
        Assert.Equal(HttpStatusCode.NotFound, firstResponse.StatusCode);

        var validTicket = await TestHelpers.CreateTicketAsync(
            _fixture.Factory.Services,
            eventName: "Retry After 404 Concert",
            price: 150.00m,
            cancellationToken: ct);

        using var secondResponse = await TestHelpers.PostBuyTicketAsync(
            client,
            validTicket.Id,
            TestHelpers.JohnUserId,
            idempotencyKey,
            ct);
        Assert.Equal(HttpStatusCode.OK, secondResponse.StatusCode);

        var secondBody = await secondResponse.Content.ReadFromJsonAsync<BuyTicketResponse>(cancellationToken: ct);
        Assert.NotNull(secondBody);
        Assert.Equal(validTicket.Id, secondBody.TicketId);

        using var scope = _fixture.Factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var orderCount = await dbContext.Orders
            .AsNoTracking()
            .CountAsync(o => o.TicketId == validTicket.Id, ct);
        Assert.Equal(1, orderCount);
    }

    [Fact]
    public async Task BuyTicket_stale_in_progress_lease_is_taken_over_and_completes_purchase()
    {
        var ct = TestContext.Current.CancellationToken;
        using var client = _fixture.CreateClient();
        var ticket = await TestHelpers.CreateTicketAsync(
            _fixture.Factory.Services,
            eventName: "Stale Lease Concert",
            price: 175.00m,
            cancellationToken: ct);
        var staleKey = Guid.NewGuid().ToString();

        var tableServiceClient = _fixture.Factory.Services.GetRequiredService<TableServiceClient>();
        var tableClient = tableServiceClient.GetTableClient("IdempotencyKeys");
        await tableClient.CreateIfNotExistsAsync(ct);

        var staleEntity = new TableEntity("idempotency", staleKey)
        {
            { "Status", "InProgress" },
            { "RequestHash", "stale-request-hash" },
            { "CreatedAt", DateTimeOffset.UtcNow.AddMinutes(-5) },
            { "LockedUntil", DateTimeOffset.UtcNow.AddMinutes(-1) }
        };
        await tableClient.AddEntityAsync(staleEntity, ct);

        using var response = await TestHelpers.PostBuyTicketAsync(
            client,
            ticket.Id,
            TestHelpers.JohnUserId,
            staleKey,
            ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var body = await response.Content.ReadFromJsonAsync<BuyTicketResponse>(cancellationToken: ct);
        Assert.NotNull(body);
        Assert.Equal(ticket.Id, body.TicketId);

        using var scope = _fixture.Factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var orderCount = await dbContext.Orders
            .AsNoTracking()
            .CountAsync(o => o.TicketId == ticket.Id, ct);
        Assert.Equal(1, orderCount);
    }
}
