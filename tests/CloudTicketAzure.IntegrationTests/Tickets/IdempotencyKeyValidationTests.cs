using System.Net;
using System.Text.Json;
using CloudTicketAzure.Core.Interfaces;
using CloudTicketAzure.Features.Tickets;
using CloudTicketAzure.Infrastructure.Data;
using CloudTicketAzure.Infrastructure.Services;
using CloudTicketAzure.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace CloudTicketAzure.IntegrationTests.Tickets;

public sealed class IdempotencyKeyValidationTests
{
    private readonly IntegrationTestFixture _fixture;

    public IdempotencyKeyValidationTests(IntegrationTestFixture fixture)
    {
        _fixture = fixture;
    }

    public static TheoryData<string> InvalidIdempotencyKeys =>
    [
        new string('a', 1500),
        "order/1",
        "abc#def",
        "short7c",
        "key with spaces 123",
        new string('b', 129)
    ];

    [Theory]
    [MemberData(nameof(InvalidIdempotencyKeys))]
    public async Task BuyTicket_invalid_idempotency_key_returns_400_and_does_not_purchase_ticket(string idempotencyKey)
    {
        var ct = TestContext.Current.CancellationToken;
        using var client = _fixture.CreateClient();
        var ticket = await TestHelpers.CreateTicketAsync(_fixture.Factory.Services, cancellationToken: ct);

        using var response = await TestHelpers.PostBuyTicketAsync(
            client,
            ticket.Id,
            TestHelpers.JohnUserId,
            idempotencyKey,
            ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);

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
    public async Task BuyTicket_128_char_valid_idempotency_key_returns_200()
    {
        var ct = TestContext.Current.CancellationToken;
        using var client = _fixture.CreateClient();
        var ticket = await TestHelpers.CreateTicketAsync(_fixture.Factory.Services, cancellationToken: ct);

        var prefix = $"AbCd_0123-{Guid.NewGuid():N}-";
        var idempotencyKey = prefix + new string('z', 128 - prefix.Length);
        Assert.Equal(128, idempotencyKey.Length);

        using var response = await TestHelpers.PostBuyTicketAsync(
            client,
            ticket.Id,
            TestHelpers.JohnUserId,
            idempotencyKey,
            ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var body = await response.Content.ReadAsStringAsync(ct);
        var parsed = JsonSerializer.Deserialize<BuyTicketResponse>(
            body,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        Assert.NotNull(parsed);
        Assert.Equal(ticket.Id, parsed.TicketId);
    }

    [Fact]
    public async Task BuyTicket_cache_write_failure_still_returns_200_with_committed_order()
    {
        var ct = TestContext.Current.CancellationToken;
        var failingIdempotencyService = new FailingSaveIdempotencyService();

        await using var factory = _fixture.Factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IIdempotencyService>();
                services.AddSingleton<IIdempotencyService>(failingIdempotencyService);

                var outboxDescriptors = services
                    .Where(d => d.ServiceType == typeof(IHostedService)
                                && d.ImplementationType == typeof(OutboxProcessor))
                    .ToList();

                foreach (var descriptor in outboxDescriptors)
                {
                    services.Remove(descriptor);
                }
            });
        });

        using var client = factory.CreateClient();
        var ticket = await TestHelpers.CreateTicketAsync(_fixture.Factory.Services, cancellationToken: ct);
        var idempotencyKey = Guid.NewGuid().ToString();

        using var response = await TestHelpers.PostBuyTicketAsync(
            client,
            ticket.Id,
            TestHelpers.JohnUserId,
            idempotencyKey,
            ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1, failingIdempotencyService.SaveAttempts);

        var body = await response.Content.ReadAsStringAsync(ct);
        var parsed = JsonSerializer.Deserialize<BuyTicketResponse>(
            body,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        Assert.NotNull(parsed);
        Assert.Equal(ticket.Id, parsed.TicketId);

        using var scope = _fixture.Factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var orderCount = await dbContext.Orders
            .AsNoTracking()
            .CountAsync(o => o.TicketId == ticket.Id, ct);
        Assert.Equal(1, orderCount);
    }

    private sealed class FailingSaveIdempotencyService : IIdempotencyService
    {
        public int SaveAttempts { get; private set; }

        public Task<IdempotencyReservation> TryReserveAsync(
            string key,
            string requestHash,
            TimeSpan lease,
            CancellationToken ct)
        {
            return Task.FromResult(
                new IdempotencyReservation(IdempotencyReservationStatus.Reserved, requestHash));
        }

        public Task CompleteAsync(
            string key,
            string requestHash,
            string responseBody,
            int statusCode,
            CancellationToken ct)
        {
            SaveAttempts++;
            throw new InvalidOperationException("Simulated Table Storage failure.");
        }

        public Task ReleaseAsync(string key, CancellationToken ct)
        {
            return Task.CompletedTask;
        }
    }
}
