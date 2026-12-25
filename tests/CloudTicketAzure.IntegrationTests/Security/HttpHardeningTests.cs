using System.Net;
using System.Text;
using System.Text.Json;
using CloudTicketAzure.Infrastructure.Data;
using CloudTicketAzure.Infrastructure.Services;
using CloudTicketAzure.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace CloudTicketAzure.IntegrationTests.Security;

public sealed class HttpHardeningTests
{
    private readonly IntegrationTestFixture _fixture;

    public HttpHardeningTests(IntegrationTestFixture fixture)
    {
        _fixture = fixture;
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/api/tickets")]
    public async Task Responses_include_expected_security_headers(string path)
    {
        var ct = TestContext.Current.CancellationToken;
        using var client = _fixture.CreateClient();

        using var response = await client.GetAsync(path, ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.False(response.Headers.Contains("Server"));

        AssertHeaderEquals(response, "X-Content-Type-Options", "nosniff");
        AssertHeaderEquals(response, "X-Frame-Options", "DENY");
        AssertHeaderEquals(response, "Referrer-Policy", "strict-origin-when-cross-origin");
        AssertHeaderEquals(response, "Permissions-Policy", "camera=(), microphone=(), geolocation=(), payment=()");
        AssertHeaderEquals(response, "Cross-Origin-Opener-Policy", "same-origin");

        Assert.True(
            response.Headers.TryGetValues("Content-Security-Policy", out var cspValues),
            "Missing Content-Security-Policy header.");
        var csp = string.Join("; ", cspValues);
        Assert.Contains("frame-ancestors 'none'", csp);
        Assert.Contains("script-src 'self'", csp);
    }

    [Fact]
    public async Task BuyTicket_body_larger_than_64KB_returns_413_json_and_creates_no_order()
    {
        var ct = TestContext.Current.CancellationToken;
        using var client = _fixture.CreateClient();
        var ticket = await TestHelpers.CreateTicketAsync(_fixture.Factory.Services, cancellationToken: ct);

        var oversizedPayload = JsonSerializer.Serialize(new
        {
            ticketId = ticket.Id,
            userId = TestHelpers.JohnUserId,
            padding = new string('x', 70 * 1024)
        });

        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/tickets/buy")
        {
            Content = new StringContent(oversizedPayload, Encoding.UTF8, "application/json")
        };
        request.Headers.TryAddWithoutValidation("Idempotency-Key", Guid.NewGuid().ToString());

        using var response = await client.SendAsync(request, ct);

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);

        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        Assert.False(string.IsNullOrWhiteSpace(doc.RootElement.GetProperty("error").GetString()));

        using var scope = _fixture.Factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var orderExists = await dbContext.Orders
            .AsNoTracking()
            .AnyAsync(o => o.TicketId == ticket.Id, ct);
        Assert.False(orderExists);

        var dbTicket = await dbContext.Tickets
            .AsNoTracking()
            .SingleAsync(t => t.Id == ticket.Id, ct);
        Assert.False(dbTicket.IsSold);
    }

    [Fact]
    public async Task BuyTicket_rate_limit_returns_429_with_retry_after_while_other_endpoints_remain_available()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var factory = _fixture.Factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("RateLimiting:BuyPermitLimit", "3");
            builder.ConfigureTestServices(RemoveOutboxProcessor);
        });
        using var client = factory.CreateClient();

        var tickets = new List<Guid>(4);
        for (var i = 0; i < 4; i++)
        {
            var ticket = await TestHelpers.CreateTicketAsync(_fixture.Factory.Services, cancellationToken: ct);
            tickets.Add(ticket.Id);
        }

        for (var i = 0; i < 3; i++)
        {
            using var buyResponse = await TestHelpers.PostBuyTicketAsync(
                client,
                tickets[i],
                TestHelpers.JohnUserId,
                Guid.NewGuid().ToString(),
                ct);

            Assert.NotEqual(HttpStatusCode.TooManyRequests, buyResponse.StatusCode);
            Assert.Equal(HttpStatusCode.OK, buyResponse.StatusCode);
        }

        using var throttledResponse = await TestHelpers.PostBuyTicketAsync(
            client,
            tickets[3],
            TestHelpers.JohnUserId,
            Guid.NewGuid().ToString(),
            ct);

        Assert.Equal(HttpStatusCode.TooManyRequests, throttledResponse.StatusCode);
        Assert.True(
            throttledResponse.Headers.TryGetValues("Retry-After", out var retryAfterValues),
            "Missing Retry-After header on 429 response.");
        var retryAfter = Assert.Single(retryAfterValues);
        Assert.True(int.TryParse(retryAfter, out var retrySeconds) && retrySeconds > 0);

        using var errorDoc = JsonDocument.Parse(await throttledResponse.Content.ReadAsStringAsync(ct));
        Assert.False(string.IsNullOrWhiteSpace(errorDoc.RootElement.GetProperty("error").GetString()));

        using (var scope = _fixture.Factory.Services.CreateScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var fourthOrderExists = await dbContext.Orders
                .AsNoTracking()
                .AnyAsync(o => o.TicketId == tickets[3], ct);
            Assert.False(fourthOrderExists);
        }

        using var apiResponse = await client.GetAsync("/api/tickets", ct);
        Assert.Equal(HttpStatusCode.OK, apiResponse.StatusCode);

        using var spaResponse = await client.GetAsync("/", ct);
        Assert.Equal(HttpStatusCode.OK, spaResponse.StatusCode);
    }

    [Fact]
    public async Task Production_https_response_includes_hsts_header()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var factory = _fixture.Factory.WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Production");
            builder.ConfigureTestServices(RemoveOutboxProcessor);
        });
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://cloudticket.example.com")
        });

        using var response = await client.GetAsync("/api/tickets", ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(
            response.Headers.TryGetValues("Strict-Transport-Security", out var hstsValues),
            "Missing Strict-Transport-Security header in Production over HTTPS.");
        var hsts = string.Join("; ", hstsValues);
        Assert.Contains("max-age=31536000", hsts);
        Assert.Contains("includeSubDomains", hsts, StringComparison.OrdinalIgnoreCase);
    }

    private static void AssertHeaderEquals(HttpResponseMessage response, string headerName, string expectedValue)
    {
        Assert.True(
            response.Headers.TryGetValues(headerName, out var values),
            $"Missing expected header '{headerName}'.");
        Assert.Equal(expectedValue, string.Join(", ", values));
    }

    private static void RemoveOutboxProcessor(IServiceCollection services)
    {
        var outboxDescriptors = services
            .Where(d => d.ServiceType == typeof(IHostedService)
                        && d.ImplementationType == typeof(OutboxProcessor))
            .ToList();

        foreach (var descriptor in outboxDescriptors)
        {
            services.Remove(descriptor);
        }
    }
}
