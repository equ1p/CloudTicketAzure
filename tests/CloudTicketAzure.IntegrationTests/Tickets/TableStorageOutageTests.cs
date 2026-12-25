using System.Diagnostics;
using System.Net;
using System.Text.Json;
using CloudTicketAzure.Infrastructure.Data;
using CloudTicketAzure.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CloudTicketAzure.IntegrationTests.Tickets;

public sealed class TableStorageOutageTests
{
    private const string UnreachableTableStorageConnectionString =
        "DefaultEndpointsProtocol=http;AccountName=devstoreaccount1;" +
        "AccountKey=Eby8vdM02xNOcqFlqUwJPLlmEtlCDXJ1OUzFT50uSRZ6IFsuFq2UVErCz4I6tq/K1SZFPTOtr/KBHBeksoGMGw==;" +
        "TableEndpoint=http://127.0.0.1:1/devstoreaccount1;";

    private readonly IntegrationTestFixture _fixture;

    public TableStorageOutageTests(IntegrationTestFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task GetUsers_returns_200_even_when_table_storage_is_unreachable()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var factory = CreateUnreachableTableFactory();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/api/users", ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task GetTickets_returns_200_even_when_table_storage_is_unreachable()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var factory = CreateUnreachableTableFactory();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/api/tickets", ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task GetRoot_returns_200_html_even_when_table_storage_is_unreachable()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var factory = CreateUnreachableTableFactory();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/", ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/html", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task BuyTicket_returns_503_with_retry_after_and_does_not_purchase_when_table_storage_is_unreachable()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var factory = CreateUnreachableTableFactory();
        using var client = factory.CreateClient();

        var ticket = await TestHelpers.CreateTicketAsync(_fixture.Factory.Services, cancellationToken: ct);
        var idempotencyKey = Guid.NewGuid().ToString();

        var stopwatch = Stopwatch.StartNew();
        using var response = await TestHelpers.PostBuyTicketAsync(
            client,
            ticket.Id,
            TestHelpers.JohnUserId,
            idempotencyKey,
            ct);
        stopwatch.Stop();

        Assert.True(
            stopwatch.Elapsed < TimeSpan.FromSeconds(30),
            $"Expected buy request to fail fast within 30 s, but took {stopwatch.Elapsed.TotalSeconds:F2} s.");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.True(response.Headers.TryGetValues("Retry-After", out var retryAfterValues));
        Assert.Contains("5", retryAfterValues);

        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        Assert.False(string.IsNullOrWhiteSpace(doc.RootElement.GetProperty("error").GetString()));

        using var scope = _fixture.Factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var dbTicket = await dbContext.Tickets
            .AsNoTracking()
            .SingleAsync(t => t.Id == ticket.Id, ct);
        Assert.False(dbTicket.IsSold);

        var orderExists = await dbContext.Orders
            .AsNoTracking()
            .AnyAsync(o => o.TicketId == ticket.Id, ct);
        Assert.False(orderExists);
    }

    [Fact]
    public async Task GetHealth_returns_200_with_degraded_table_storage_and_healthy_sql_when_table_storage_is_unreachable()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var factory = CreateUnreachableTableFactory();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/health", ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var body = await response.Content.ReadAsStringAsync(ct);
        Assert.DoesNotContain("127.0.0.1", body, StringComparison.OrdinalIgnoreCase);

        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        Assert.Equal("Degraded", root.GetProperty("status").GetString());

        var checks = root.GetProperty("checks");
        Assert.Equal("Healthy", checks.GetProperty("sql").GetProperty("status").GetString());
        Assert.Equal("Degraded", checks.GetProperty("tableStorage").GetProperty("status").GetString());
    }

    private CloudTicketApiFactory CreateUnreachableTableFactory()
    {
        return new CloudTicketApiFactory(
            _fixture.SqlConnectionString,
            UnreachableTableStorageConnectionString,
            enableOutboxProcessor: false);
    }
}
