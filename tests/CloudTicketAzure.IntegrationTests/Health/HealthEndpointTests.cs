using System.Net;
using System.Text.Json;
using CloudTicketAzure.IntegrationTests.Infrastructure;

namespace CloudTicketAzure.IntegrationTests.Health;

public sealed class HealthEndpointTests
{
    private const string UnreachableSqlConnectionString =
        "Server=127.0.0.1,1;Database=CloudTicketTestDb;User Id=sa;Password=InvalidPassword1!;TrustServerCertificate=True;Connect Timeout=1;";

    private readonly IntegrationTestFixture _fixture;

    public HealthEndpointTests(IntegrationTestFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task GetHealth_returns_200_with_healthy_sql_and_table_storage()
    {
        var ct = TestContext.Current.CancellationToken;
        using var client = _fixture.CreateClient();

        using var response = await client.GetAsync("/health", ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var body = await response.Content.ReadAsStringAsync(ct);
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;

        var overallStatus = root.GetProperty("status").GetString();
        Assert.Contains(overallStatus, new[] { "Healthy", "Degraded" });

        var checks = root.GetProperty("checks");

        var sql = checks.GetProperty("sql");
        Assert.Equal("Healthy", sql.GetProperty("status").GetString());
        Assert.True(sql.GetProperty("durationMs").GetInt64() >= 0);

        var tableStorage = checks.GetProperty("tableStorage");
        Assert.Equal("Healthy", tableStorage.GetProperty("status").GetString());
        Assert.True(tableStorage.GetProperty("durationMs").GetInt64() >= 0);

        var serviceBus = checks.GetProperty("serviceBus");
        var serviceBusStatus = serviceBus.GetProperty("status").GetString();
        Assert.Contains(serviceBusStatus, new[] { "Healthy", "Degraded", "Unhealthy" });
        Assert.True(serviceBus.GetProperty("durationMs").GetInt64() >= 0);
    }

    [Fact]
    public async Task GetHealth_returns_503_unhealthy_when_sql_is_unreachable()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var factory = new CloudTicketApiFactory(
            UnreachableSqlConnectionString,
            _fixture.AzuriteConnectionString,
            enableOutboxProcessor: false);
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/health", ct);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);

        var body = await response.Content.ReadAsStringAsync(ct);
        Assert.DoesNotContain("127.0.0.1", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("InvalidPassword", body, StringComparison.OrdinalIgnoreCase);

        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        Assert.Equal("Unhealthy", root.GetProperty("status").GetString());

        var checks = root.GetProperty("checks");
        Assert.Equal("Unhealthy", checks.GetProperty("sql").GetProperty("status").GetString());
        Assert.Equal("Healthy", checks.GetProperty("tableStorage").GetProperty("status").GetString());
    }
}
