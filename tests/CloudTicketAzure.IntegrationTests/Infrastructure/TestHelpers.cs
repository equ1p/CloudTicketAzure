using System.Net.Http.Json;
using CloudTicketAzure.Core.Entities;
using CloudTicketAzure.Features.Tickets;
using CloudTicketAzure.Infrastructure.Data;
using Microsoft.Extensions.DependencyInjection;

namespace CloudTicketAzure.IntegrationTests.Infrastructure;

public static class TestHelpers
{
    public static readonly Guid JohnUserId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    public static readonly Guid JaneUserId = Guid.Parse("22222222-2222-2222-2222-222222222222");

    public const string JohnEmail = "john@example.com";
    public const string JohnName = "John Doe";
    public const string JaneEmail = "jane@example.com";
    public const string JaneName = "Jane Smith";

    public static async Task<Ticket> CreateTicketAsync(
        IServiceProvider services,
        string? eventName = null,
        decimal price = 100.00m,
        CancellationToken cancellationToken = default)
    {
        var ticket = new Ticket
        {
            Id = Guid.NewGuid(),
            EventName = eventName ?? $"Test Event {Guid.NewGuid():N}",
            Price = price,
            IsSold = false
        };

        using var scope = services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        dbContext.Tickets.Add(ticket);
        await dbContext.SaveChangesAsync(cancellationToken);

        return ticket;
    }

    public static async Task<User> CreateUserAsync(
        IServiceProvider services,
        string? name = null,
        string? email = null,
        CancellationToken cancellationToken = default)
    {
        var id = Guid.NewGuid();
        var user = new User
        {
            Id = id,
            Name = name ?? $"Test User {id:N}",
            Email = email ?? $"user-{id:N}@example.com"
        };

        using var scope = services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        dbContext.Users.Add(user);
        await dbContext.SaveChangesAsync(cancellationToken);

        return user;
    }

    public static Task<HttpResponseMessage> PostBuyTicketAsync(
        HttpClient client,
        Guid ticketId,
        Guid userId,
        string? idempotencyKey,
        CancellationToken cancellationToken = default)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/tickets/buy")
        {
            Content = JsonContent.Create(new BuyTicketRequest
            {
                TicketId = ticketId,
                UserId = userId
            })
        };

        if (idempotencyKey is not null)
        {
            request.Headers.TryAddWithoutValidation("Idempotency-Key", idempotencyKey);
        }

        return client.SendAsync(request, cancellationToken);
    }

    public static async Task<bool> WaitUntilAsync(
        Func<Task<bool>> condition,
        TimeSpan timeout,
        TimeSpan? pollInterval = null,
        CancellationToken cancellationToken = default)
    {
        var interval = pollInterval ?? TimeSpan.FromMilliseconds(250);
        var deadline = DateTime.UtcNow + timeout;

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (await condition())
                return true;

            if (DateTime.UtcNow >= deadline)
                return false;

            var remaining = deadline - DateTime.UtcNow;
            var delay = remaining < interval ? remaining : interval;
            if (delay > TimeSpan.Zero)
                await Task.Delay(delay, cancellationToken);
        }
    }
}
