using System.Collections.Concurrent;
using System.Text.Json;
using CloudTicketAzure.Functions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace CloudTicketAzure.IntegrationTests.Functions;

public sealed class EmailSenderFunctionTests
{
    [Fact]
    public async Task Run_with_valid_payload_completes_successfully()
    {
        var function = new EmailSenderFunction(
            NullLogger<EmailSenderFunction>.Instance,
            new InMemoryEmailDeliveryLog());
        var payload = JsonSerializer.Serialize(new
        {
            OrderId = Guid.NewGuid(),
            TicketId = Guid.NewGuid(),
            UserEmail = "john@example.com",
            EventName = "Ocean Elzy Concert",
            TotalAmount = 1500.00m
        });

        await function.Run(payload, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Run_with_malformed_json_throws()
    {
        var logger = new CapturingLogger<EmailSenderFunction>();
        var function = new EmailSenderFunction(logger, new InMemoryEmailDeliveryLog());
        const string malformedPayload = "{ not valid json john@example.com";

        await Assert.ThrowsAsync<JsonException>(
            () => function.Run(malformedPayload, TestContext.Current.CancellationToken));

        var errorLogs = logger.Entries.Where(e => e.Level == LogLevel.Error).ToList();
        Assert.NotEmpty(errorLogs);
        Assert.All(errorLogs, e =>
        {
            Assert.DoesNotContain(malformedPayload, e.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("john@example.com", e.Message, StringComparison.Ordinal);
        });
    }

    [Fact]
    public async Task Run_with_payload_missing_OrderId_throws()
    {
        var logger = new CapturingLogger<EmailSenderFunction>();
        var function = new EmailSenderFunction(logger, new InMemoryEmailDeliveryLog());
        var payload = JsonSerializer.Serialize(new
        {
            TicketId = Guid.NewGuid(),
            UserEmail = "john@example.com",
            EventName = "Ocean Elzy Concert",
            TotalAmount = 1500.00m
        });

        await Assert.ThrowsAsync<KeyNotFoundException>(
            () => function.Run(payload, TestContext.Current.CancellationToken));

        var errorLogs = logger.Entries.Where(e => e.Level == LogLevel.Error).ToList();
        Assert.NotEmpty(errorLogs);
        Assert.All(errorLogs, e =>
            Assert.DoesNotContain("john@example.com", e.Message, StringComparison.Ordinal));
    }

    [Fact]
    public void FormatAmount_uses_ukrainian_hryvnia_currency()
    {
        var formatted = EmailSenderFunction.FormatAmount(1500.00m);
        var normalized = formatted
            .Replace('\u00A0', ' ')
            .Replace('\u202F', ' ');

        Assert.Contains("₴", normalized, StringComparison.Ordinal);
        Assert.Contains("1 500,00", normalized, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Run_does_not_throw_when_MarkSentAsync_fails_after_sending()
    {
        var logger = new CapturingLogger<EmailSenderFunction>();
        var deliveryLog = new InMemoryEmailDeliveryLog { ThrowOnMarkSent = true };
        var function = new EmailSenderFunction(logger, deliveryLog);
        var orderId = Guid.NewGuid().ToString();
        var payload = JsonSerializer.Serialize(new
        {
            OrderId = orderId,
            TicketId = Guid.NewGuid(),
            UserEmail = "john@example.com",
            EventName = "Ocean Elzy Concert",
            TotalAmount = 1500.00m
        });

        await function.Run(payload, TestContext.Current.CancellationToken);

        Assert.Contains(
            logger.Entries,
            e => e.Level == LogLevel.Information
                 && e.Message.Contains("Email sent successfully", StringComparison.Ordinal));
        Assert.Contains(
            logger.Entries,
            e => e.Level == LogLevel.Warning
                 && e.Message.Contains(orderId, StringComparison.Ordinal));
    }

    internal sealed class InMemoryEmailDeliveryLog : IEmailDeliveryLog
    {
        private readonly ConcurrentDictionary<string, EmailDeliveryClaim> _states = new(StringComparer.Ordinal);

        public bool ThrowOnMarkSent { get; init; }

        public Task<EmailDeliveryClaim> TryClaimAsync(string orderId, CancellationToken ct)
        {
            if (_states.TryAdd(orderId, EmailDeliveryClaim.InProgress))
            {
                return Task.FromResult(EmailDeliveryClaim.Claimed);
            }

            return Task.FromResult(_states[orderId]);
        }

        public Task MarkSentAsync(string orderId, CancellationToken ct)
        {
            if (ThrowOnMarkSent)
            {
                throw new InvalidOperationException("Simulated storage outage on MarkSent.");
            }

            _states[orderId] = EmailDeliveryClaim.AlreadySent;
            return Task.CompletedTask;
        }

        public Task ReleaseAsync(string orderId, CancellationToken ct)
        {
            _states.TryRemove(orderId, out _);
            return Task.CompletedTask;
        }
    }

    internal sealed class CapturingLogger<T> : ILogger<T>
    {
        private readonly ConcurrentQueue<(LogLevel Level, string Message)> _entries = new();

        public IReadOnlyCollection<(LogLevel Level, string Message)> Entries => _entries.ToArray();

        public IDisposable BeginScope<TState>(TState state) where TState : notnull => NullScope.Instance;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            _entries.Enqueue((logLevel, formatter(state, exception)));
        }

        private sealed class NullScope : IDisposable
        {
            public static readonly NullScope Instance = new();
            public void Dispose() { }
        }
    }
}
