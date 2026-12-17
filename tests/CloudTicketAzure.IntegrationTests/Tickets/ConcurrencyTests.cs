using System.Net;
using CloudTicketAzure.Infrastructure.Data;
using CloudTicketAzure.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CloudTicketAzure.IntegrationTests.Tickets;

public sealed class ConcurrencyTests
{
    private readonly IntegrationTestFixture _fixture;

    public ConcurrencyTests(IntegrationTestFixture fixture)
    {
        _fixture = fixture;
    }

    // Defect D7: losing concurrent buyers hit the unique index IX_Orders_TicketId (DbUpdateException → 500)
    // before the RowVersion check, and TicketService only catches DbUpdateConcurrencyException.
    [Fact]
    [Trait("Category", "KnownDefect")]
    public async Task BuyTicket_ten_parallel_requests_with_distinct_keys_allow_exactly_one_purchase()
    {
        const int requestCount = 10;
        var ct = TestContext.Current.CancellationToken;
        using var client = _fixture.CreateClient();
        var ticket = await TestHelpers.CreateTicketAsync(_fixture.Factory.Services, price: 750.00m, cancellationToken: ct);
        var startGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var tasks = Enumerable.Range(0, requestCount)
            .Select(_ => Task.Run(async () =>
            {
                await startGate.Task;
                try
                {
                    using var response = await TestHelpers.PostBuyTicketAsync(
                        client,
                        ticket.Id,
                        TestHelpers.JohnUserId,
                        Guid.NewGuid().ToString(),
                        ct);
                    var body = await response.Content.ReadAsStringAsync(ct);
                    return (StatusCode: response.StatusCode, Detail: body);
                }
                catch (Exception ex)
                {
                    var detail = ex.InnerException is not null
                        ? $"{ex.GetType().Name}: {ex.Message} -> {ex.InnerException.GetType().Name}: {ex.InnerException.Message}"
                        : $"{ex.GetType().Name}: {ex.Message}";
                    return (StatusCode: HttpStatusCode.InternalServerError, Detail: detail);
                }
            }, ct))
            .ToArray();

        startGate.SetResult();
        var results = await Task.WhenAll(tasks);

        var summary = string.Join(
            ", ",
            results
                .GroupBy(r => (int)r.StatusCode)
                .OrderBy(g => g.Key)
                .Select(g => $"{g.Count()}x {g.Key}"));

        var okCount = results.Count(r => r.StatusCode == HttpStatusCode.OK);
        var conflictCount = results.Count(r => r.StatusCode == HttpStatusCode.Conflict);
        var unexpectedDetails = string.Join(
            " | ",
            results
                .Where(r => r.StatusCode != HttpStatusCode.OK && r.StatusCode != HttpStatusCode.Conflict)
                .Select(r => $"{(int)r.StatusCode}: {r.Detail}"));

        Assert.True(
            okCount == 1 && conflictCount == requestCount - 1,
            $"Expected 1x 200 and {requestCount - 1}x 409, got [{summary}]. Unexpected responses: {unexpectedDetails}");

        using var scope = _fixture.Factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var orderCount = await dbContext.Orders.CountAsync(o => o.TicketId == ticket.Id, ct);
        Assert.Equal(1, orderCount);
    }
}
