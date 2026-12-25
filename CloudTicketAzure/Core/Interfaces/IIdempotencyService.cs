namespace CloudTicketAzure.Core.Interfaces;

public interface IIdempotencyService
{
    Task<IdempotencyReservation> TryReserveAsync(string key, string requestHash, TimeSpan lease, CancellationToken ct);
    Task CompleteAsync(string key, string requestHash, string responseBody, int statusCode, CancellationToken ct);
    Task ReleaseAsync(string key, CancellationToken ct);
}
