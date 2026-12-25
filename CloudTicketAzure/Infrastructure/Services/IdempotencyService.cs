using Azure;
using Azure.Data.Tables;
using CloudTicketAzure.Core.Interfaces;

namespace CloudTicketAzure.Infrastructure.Services;

public class IdempotencyService : IIdempotencyService
{
    private const string TableName = "IdempotencyKeys";
    private const string PartitionKey = "idempotency";
    private const string StatusInProgress = "InProgress";
    private const string StatusCompleted = "Completed";
    private const int MaxReserveAttempts = 3;

    private readonly TableClient _tableClient;

    public IdempotencyService(TableServiceClient tableServiceClient)
    {
        _tableClient = tableServiceClient.GetTableClient(TableName);
    }

    public async Task EnsureTableExistsAsync(CancellationToken ct)
    {
        await _tableClient.CreateIfNotExistsAsync(ct);
    }

    public async Task<IdempotencyReservation> TryReserveAsync(
        string key,
        string requestHash,
        TimeSpan lease,
        CancellationToken ct)
    {
        var tableEnsured = false;

        for (var attempt = 0; attempt < MaxReserveAttempts; attempt++)
        {
            var now = DateTimeOffset.UtcNow;
            var entity = CreateInProgressEntity(key, requestHash, now, lease);

            try
            {
                await _tableClient.AddEntityAsync(entity, ct);
                return new IdempotencyReservation(IdempotencyReservationStatus.Reserved, requestHash);
            }
            catch (RequestFailedException ex) when (
                !tableEnsured
                && ex.Status == 404
                && string.Equals(ex.ErrorCode, "TableNotFound", StringComparison.Ordinal))
            {
                tableEnsured = true;
                await EnsureTableExistsAsync(ct);
                attempt--;
                continue;
            }
            catch (RequestFailedException ex) when (ex.Status == 409)
            {
                TableEntity existing;
                try
                {
                    var response = await _tableClient.GetEntityAsync<TableEntity>(
                        PartitionKey,
                        key,
                        cancellationToken: ct);
                    existing = response.Value;
                }
                catch (RequestFailedException readEx) when (readEx.Status == 404)
                {
                    continue;
                }

                var status = existing.GetString("Status");
                var lockedUntil = existing.GetDateTimeOffset("LockedUntil");

                if (string.Equals(status, StatusInProgress, StringComparison.Ordinal)
                    && lockedUntil.HasValue
                    && lockedUntil.Value < now)
                {
                    var takeoverNow = DateTimeOffset.UtcNow;
                    var replacement = CreateInProgressEntity(key, requestHash, takeoverNow, lease);

                    try
                    {
                        await _tableClient.UpdateEntityAsync(
                            replacement,
                            existing.ETag,
                            TableUpdateMode.Replace,
                            ct);
                        return new IdempotencyReservation(IdempotencyReservationStatus.Reserved, requestHash);
                    }
                    catch (RequestFailedException updateEx) when (updateEx.Status == 412)
                    {
                        try
                        {
                            var reread = await _tableClient.GetEntityAsync<TableEntity>(
                                PartitionKey,
                                key,
                                cancellationToken: ct);
                            return MapExistingEntity(reread.Value);
                        }
                        catch (RequestFailedException rereadEx) when (rereadEx.Status == 404)
                        {
                            continue;
                        }
                    }
                    catch (RequestFailedException updateEx) when (updateEx.Status == 404)
                    {
                        continue;
                    }
                }

                return MapExistingEntity(existing);
            }
        }

        return new IdempotencyReservation(IdempotencyReservationStatus.InProgress, requestHash);
    }

    public async Task CompleteAsync(
        string key,
        string requestHash,
        string responseBody,
        int statusCode,
        CancellationToken ct)
    {
        var entity = new TableEntity(PartitionKey, key)
        {
            { "Status", StatusCompleted },
            { "RequestHash", requestHash },
            { "ResponseBody", responseBody },
            { "StatusCode", statusCode },
            { "CreatedAt", DateTimeOffset.UtcNow }
        };

        await _tableClient.UpsertEntityAsync(entity, TableUpdateMode.Replace, ct);
    }

    public async Task ReleaseAsync(string key, CancellationToken ct)
    {
        try
        {
            await _tableClient.DeleteEntityAsync(PartitionKey, key, ETag.All, ct);
        }
        catch (RequestFailedException ex) when (ex.Status == 404)
        {
            // Already deleted or never existed.
        }
    }

    private static TableEntity CreateInProgressEntity(
        string key,
        string requestHash,
        DateTimeOffset now,
        TimeSpan lease)
    {
        return new TableEntity(PartitionKey, key)
        {
            { "Status", StatusInProgress },
            { "RequestHash", requestHash },
            { "CreatedAt", now },
            { "LockedUntil", now + lease }
        };
    }

    private static IdempotencyReservation MapExistingEntity(TableEntity entity)
    {
        var status = entity.GetString("Status");
        var requestHash = entity.GetString("RequestHash");

        if (string.Equals(status, StatusInProgress, StringComparison.Ordinal))
        {
            return new IdempotencyReservation(
                IdempotencyReservationStatus.InProgress,
                RequestHash: requestHash);
        }

        return new IdempotencyReservation(
            IdempotencyReservationStatus.Completed,
            RequestHash: requestHash,
            ResponseBody: entity.GetString("ResponseBody"),
            StatusCode: entity.GetInt32("StatusCode"));
    }
}
