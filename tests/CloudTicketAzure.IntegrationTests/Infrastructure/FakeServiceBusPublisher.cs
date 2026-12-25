using System.Collections.Concurrent;
using CloudTicketAzure.Core.Interfaces;

namespace CloudTicketAzure.IntegrationTests.Infrastructure;

public sealed record PublishedMessage(Guid MessageId, string MessageBody, string MessageType, DateTime PublishedAtUtc);

public sealed class FakeServiceBusPublisher : IServiceBusPublisher
{
    private readonly ConcurrentQueue<PublishedMessage> _messages = new();
    private readonly List<FailureRule> _failureRules = new();
    private readonly Lock _rulesLock = new();

    public Task PublishAsync(Guid messageId, string messageBody, string messageType)
    {
        Exception? exceptionToThrow = null;

        lock (_rulesLock)
        {
            for (var i = 0; i < _failureRules.Count; i++)
            {
                var rule = _failureRules[i];
                if (!rule.Predicate(messageBody, messageType))
                    continue;

                exceptionToThrow = rule.ExceptionFactory();
                rule.RemainingFailures--;

                if (rule.RemainingFailures == 0)
                    _failureRules.RemoveAt(i);

                break;
            }
        }

        if (exceptionToThrow is not null)
            return Task.FromException(exceptionToThrow);

        _messages.Enqueue(new PublishedMessage(messageId, messageBody, messageType, DateTime.UtcNow));
        return Task.CompletedTask;
    }

    public IDisposable FailOnce(Func<string, string, bool> predicate, string errorMessage)
    {
        return AddFailureRule(predicate, () => new InvalidOperationException(errorMessage), maxFailures: 1);
    }

    public IDisposable FailAlways(Func<string, string, bool> predicate, string errorMessage)
    {
        return AddFailureRule(predicate, () => new InvalidOperationException(errorMessage), maxFailures: int.MaxValue);
    }

    public IDisposable AddFailureRule(
        Func<string, string, bool> predicate,
        Func<Exception> exceptionFactory,
        int maxFailures)
    {
        var rule = new FailureRule(predicate, exceptionFactory, maxFailures);

        lock (_rulesLock)
        {
            _failureRules.Add(rule);
        }

        return new RuleRegistration(this, rule);
    }

    public IReadOnlyList<PublishedMessage> GetMessages()
    {
        return _messages.ToArray();
    }

    public IReadOnlyList<PublishedMessage> GetMessagesContaining(string substring)
    {
        return _messages
            .Where(m => m.MessageBody.Contains(substring, StringComparison.Ordinal))
            .ToArray();
    }

    public int CountMessagesContaining(string substring)
    {
        return _messages.Count(m => m.MessageBody.Contains(substring, StringComparison.Ordinal));
    }

    private void RemoveRule(FailureRule rule)
    {
        lock (_rulesLock)
        {
            _failureRules.Remove(rule);
        }
    }

    private sealed class FailureRule
    {
        public FailureRule(Func<string, string, bool> predicate, Func<Exception> exceptionFactory, int remainingFailures)
        {
            Predicate = predicate;
            ExceptionFactory = exceptionFactory;
            RemainingFailures = remainingFailures;
        }

        public Func<string, string, bool> Predicate { get; }
        public Func<Exception> ExceptionFactory { get; }
        public int RemainingFailures { get; set; }
    }

    private sealed class RuleRegistration : IDisposable
    {
        private readonly FakeServiceBusPublisher _owner;
        private readonly FailureRule _rule;

        public RuleRegistration(FakeServiceBusPublisher owner, FailureRule rule)
        {
            _owner = owner;
            _rule = rule;
        }

        public void Dispose()
        {
            _owner.RemoveRule(_rule);
        }
    }
}
