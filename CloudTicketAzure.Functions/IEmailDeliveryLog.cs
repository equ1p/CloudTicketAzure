namespace CloudTicketAzure.Functions;

public enum EmailDeliveryClaim
{
    Claimed,
    AlreadySent,
    InProgress
}

public interface IEmailDeliveryLog
{
    Task<EmailDeliveryClaim> TryClaimAsync(string orderId, CancellationToken ct);
    Task MarkSentAsync(string orderId, CancellationToken ct);
    Task ReleaseAsync(string orderId, CancellationToken ct);
}
