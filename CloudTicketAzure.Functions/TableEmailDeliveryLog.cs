using Azure;
using Azure.Data.Tables;

namespace CloudTicketAzure.Functions;

public class TableEmailDeliveryLog : IEmailDeliveryLog
{
    public const string TableName = "SentEmails";
    public const string PartitionKey = "order";
    public const string StatusSending = "Sending";
    public const string StatusSent = "Sent";
    private const string StatusProperty = "Status";
    private const string LockedUntilProperty = "LockedUntil";
    private const string SentAtProperty = "SentAt";
    private const int MaxClaimAttempts = 3;
    private static readonly TimeSpan LeaseDuration = TimeSpan.FromMinutes(2);

    private readonly TableClient _tableClient;
    private readonly SemaphoreSlim _tableInitLock = new(1, 1);
    private volatile bool _tableCreated;

    public TableEmailDeliveryLog(TableServiceClient tableServiceClient)
    {
        _tableClient = tableServiceClient.GetTableClient(TableName);
    }

    public async Task<EmailDeliveryClaim> TryClaimAsync(string orderId, CancellationToken ct)
    {
        await EnsureTableExistsAsync(ct);

        for (var attempt = 0; attempt < MaxClaimAttempts; attempt++)
        {
            var now = DateTimeOffset.UtcNow;
            var entity = CreateSendingEntity(orderId, now);

            try
            {
                await _tableClient.AddEntityAsync(entity, ct);
                return EmailDeliveryClaim.Claimed;
            }
            catch (RequestFailedException ex) when (ex.Status == 409)
            {
                TableEntity existing;
                try
                {
                    var response = await _tableClient.GetEntityAsync<TableEntity>(
                        PartitionKey,
                        orderId,
                        cancellationToken: ct);
                    existing = response.Value;
                }
                catch (RequestFailedException readEx) when (readEx.Status == 404)
                {
                    continue;
                }

                var status = existing.GetString(StatusProperty);
                var lockedUntil = existing.GetDateTimeOffset(LockedUntilProperty);

                if (string.Equals(status, StatusSending, StringComparison.Ordinal)
                    && (!lockedUntil.HasValue || lockedUntil.Value <= now))
                {
                    var takeoverNow = DateTimeOffset.UtcNow;
                    var replacement = CreateSendingEntity(orderId, takeoverNow);

                    try
                    {
                        await _tableClient.UpdateEntityAsync(
                            replacement,
                            existing.ETag,
                            TableUpdateMode.Replace,
                            ct);
                        return EmailDeliveryClaim.Claimed;
                    }
                    catch (RequestFailedException updateEx) when (updateEx.Status == 412)
                    {
                        try
                        {
                            var reread = await _tableClient.GetEntityAsync<TableEntity>(
                                PartitionKey,
                                orderId,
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

        return EmailDeliveryClaim.InProgress;
    }

    public async Task MarkSentAsync(string orderId, CancellationToken ct)
    {
        await EnsureTableExistsAsync(ct);

        var entity = new TableEntity(PartitionKey, orderId)
        {
            { StatusProperty, StatusSent },
            { SentAtProperty, DateTimeOffset.UtcNow }
        };

        await _tableClient.UpsertEntityAsync(entity, TableUpdateMode.Replace, ct);
    }

    public async Task ReleaseAsync(string orderId, CancellationToken ct)
    {
        try
        {
            await _tableClient.DeleteEntityAsync(PartitionKey, orderId, ETag.All, ct);
        }
        catch (RequestFailedException ex) when (ex.Status == 404)
        {
            // Already deleted or never existed.
        }
    }

    private async Task EnsureTableExistsAsync(CancellationToken ct)
    {
        if (_tableCreated)
        {
            return;
        }

        await _tableInitLock.WaitAsync(ct);
        try
        {
            if (_tableCreated)
            {
                return;
            }

            await _tableClient.CreateIfNotExistsAsync(ct);
            _tableCreated = true;
        }
        finally
        {
            _tableInitLock.Release();
        }
    }

    private static TableEntity CreateSendingEntity(string orderId, DateTimeOffset now)
    {
        return new TableEntity(PartitionKey, orderId)
        {
            { StatusProperty, StatusSending },
            { LockedUntilProperty, now + LeaseDuration }
        };
    }

    private static EmailDeliveryClaim MapExistingEntity(TableEntity entity)
    {
        var status = entity.GetString(StatusProperty);
        if (string.Equals(status, StatusSent, StringComparison.Ordinal))
        {
            return EmailDeliveryClaim.AlreadySent;
        }

        return EmailDeliveryClaim.InProgress;
    }
}
