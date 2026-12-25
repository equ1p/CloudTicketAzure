namespace CloudTicketAzure.Core.Interfaces;

public enum IdempotencyReservationStatus
{
    Reserved,
    InProgress,
    Completed
}

public sealed record IdempotencyReservation(
    IdempotencyReservationStatus Status,
    string? RequestHash = null,
    string? ResponseBody = null,
    int? StatusCode = null);
