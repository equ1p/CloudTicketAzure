using System.Net;
using System.Text.Json;
using CloudTicketAzure.Features.Tickets;
using CloudTicketAzure.Infrastructure.Data;
using CloudTicketAzure.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CloudTicketAzure.IntegrationTests.Tickets;

public sealed class IdempotencyConcurrencyTests
{
    private readonly IntegrationTestFixture _fixture;

    public IdempotencyConcurrencyTests(IntegrationTestFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task Five_parallel_requests_with_same_key_and_body_all_return_200_with_same_orderId()
    {
        const int requestCount = 5;
        var ct = TestContext.Current.CancellationToken;
        using var client = _fixture.CreateClient();
        var ticket = await TestHelpers.CreateTicketAsync(_fixture.Factory.Services, price: 300.00m, cancellationToken: ct);
        var sharedKey = Guid.NewGuid().ToString();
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
                        sharedKey,
                        ct);
                    var body = await response.Content.ReadAsStringAsync(ct);
                    return (StatusCode: response.StatusCode, Body: body);
                }
                catch (Exception ex)
                {
                    var detail = ex.InnerException is not null
                        ? $"{ex.GetType().Name}: {ex.InnerException.Message}"
                        : $"{ex.GetType().Name}: {ex.Message}";
                    return (StatusCode: HttpStatusCode.InternalServerError, Body: detail);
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

        var nonOkDetails = string.Join(
            " | ",
            results
                .Where(r => r.StatusCode != HttpStatusCode.OK)
                .Select(r => $"{(int)r.StatusCode}: {r.Body}"));

        Assert.True(
            results.All(r => r.StatusCode == HttpStatusCode.OK),
            $"Expected all {requestCount} concurrent requests with the same Idempotency-Key to return 200, but got [{summary}]. Details: {nonOkDetails}");

        var jsonOptions = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
        var orderIds = results
            .Select(r => JsonSerializer.Deserialize<BuyTicketResponse>(r.Body, jsonOptions)?.OrderId)
            .ToList();

        Assert.All(orderIds, id => Assert.True(id.HasValue && id.Value != Guid.Empty));
        Assert.Single(orderIds.Distinct());

        using var scope = _fixture.Factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var orderCount = await dbContext.Orders
            .AsNoTracking()
            .CountAsync(o => o.TicketId == ticket.Id, ct);
        Assert.Equal(1, orderCount);
    }
}
