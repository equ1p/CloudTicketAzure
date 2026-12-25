using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Azure;
using CloudTicketAzure.Core.Interfaces;

namespace CloudTicketAzure.Middleware;

public partial class IdempotencyMiddleware
{
    private static readonly TimeSpan LeaseDuration = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan WaitTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(100);

    private readonly RequestDelegate _next;
    private readonly ILogger<IdempotencyMiddleware> _logger;

    public IdempotencyMiddleware(RequestDelegate next, ILogger<IdempotencyMiddleware> logger)
    {
        _next = next;
        _logger = logger;
    }

    [GeneratedRegex(@"\A[A-Za-z0-9_-]{8,128}\z", RegexOptions.CultureInvariant)]
    private static partial Regex ValidIdempotencyKeyRegex();

    public async Task InvokeAsync(HttpContext context)
    {
        if (!IsApplicable(context.Request))
        {
            await _next(context);
            return;
        }

        if (!context.Request.Headers.TryGetValue("Idempotency-Key", out var keyValues)
            || string.IsNullOrWhiteSpace(keyValues.FirstOrDefault()))
        {
            context.Response.StatusCode = 400;
            await context.Response.WriteAsJsonAsync(new
            {
                error = "The 'Idempotency-Key' header is required for this endpoint."
            });
            return;
        }

        var idempotencyKey = keyValues.First()!;

        if (!ValidIdempotencyKeyRegex().IsMatch(idempotencyKey))
        {
            context.Response.StatusCode = 400;
            await context.Response.WriteAsJsonAsync(new
            {
                error = "The 'Idempotency-Key' header must be 8-128 characters of letters, digits, '-' or '_'."
            });
            return;
        }

        var idempotencyService = context.RequestServices.GetRequiredService<IIdempotencyService>();
        var ct = context.RequestAborted;
        var requestHash = await ComputeRequestHashAsync(context.Request, ct);

        var reservation = await TryReserveOrWriteUnavailableAsync(
            context,
            idempotencyService,
            idempotencyKey,
            requestHash,
            ct);
        if (reservation is null)
        {
            return;
        }

        if (reservation.Status == IdempotencyReservationStatus.InProgress
            && string.Equals(reservation.RequestHash, requestHash, StringComparison.Ordinal))
        {
            var deadline = DateTimeOffset.UtcNow + WaitTimeout;

            while (reservation.Status == IdempotencyReservationStatus.InProgress
                   && string.Equals(reservation.RequestHash, requestHash, StringComparison.Ordinal))
            {
                var remaining = deadline - DateTimeOffset.UtcNow;
                if (remaining <= TimeSpan.Zero)
                {
                    context.Response.StatusCode = 409;
                    await context.Response.WriteAsJsonAsync(new
                    {
                        error = "A request with this Idempotency-Key is still in progress."
                    }, ct);
                    return;
                }

                var delay = remaining < PollInterval ? remaining : PollInterval;
                await Task.Delay(delay, ct);

                reservation = await TryReserveOrWriteUnavailableAsync(
                    context,
                    idempotencyService,
                    idempotencyKey,
                    requestHash,
                    ct);
                if (reservation is null)
                {
                    return;
                }
            }
        }

        if (reservation.Status is IdempotencyReservationStatus.Completed or IdempotencyReservationStatus.InProgress)
        {
            if (!string.Equals(reservation.RequestHash, requestHash, StringComparison.Ordinal))
            {
                context.Response.StatusCode = 422;
                await context.Response.WriteAsJsonAsync(new
                {
                    error = "This Idempotency-Key was already used with a different request."
                }, ct);
                return;
            }

            context.Response.StatusCode = reservation.StatusCode ?? 200;
            context.Response.ContentType = "application/json";
            await context.Response.WriteAsync(reservation.ResponseBody ?? string.Empty, ct);
            return;
        }

        var originalBodyStream = context.Response.Body;
        using var memoryStream = new MemoryStream();
        context.Response.Body = memoryStream;

        try
        {
            try
            {
                await _next(context);
            }
            catch
            {
                try
                {
                    await idempotencyService.ReleaseAsync(idempotencyKey, CancellationToken.None);
                }
                catch (Exception releaseEx)
                {
                    _logger.LogWarning(
                        releaseEx,
                        "Failed to release idempotency reservation for key {IdempotencyKey} after unhandled exception.",
                        idempotencyKey);
                }

                throw;
            }

            memoryStream.Position = 0;
            using var reader = new StreamReader(memoryStream, leaveOpen: true);
            var responseBody = await reader.ReadToEndAsync();

            if (context.Response.StatusCode >= 200 && context.Response.StatusCode < 300)
            {
                try
                {
                    await idempotencyService.CompleteAsync(
                        idempotencyKey,
                        requestHash,
                        responseBody,
                        context.Response.StatusCode,
                        CancellationToken.None);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(
                        ex,
                        "Failed to complete idempotent response for key {IdempotencyKey}.",
                        idempotencyKey);
                }
            }
            else
            {
                try
                {
                    await idempotencyService.ReleaseAsync(idempotencyKey, CancellationToken.None);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(
                        ex,
                        "Failed to release idempotency reservation for key {IdempotencyKey}.",
                        idempotencyKey);
                }
            }

            memoryStream.Position = 0;
            await memoryStream.CopyToAsync(originalBodyStream, ct);
        }
        finally
        {
            context.Response.Body = originalBodyStream;
        }
    }

    private async Task<IdempotencyReservation?> TryReserveOrWriteUnavailableAsync(
        HttpContext context,
        IIdempotencyService idempotencyService,
        string idempotencyKey,
        string requestHash,
        CancellationToken ct)
    {
        try
        {
            return await idempotencyService.TryReserveAsync(
                idempotencyKey,
                requestHash,
                LeaseDuration,
                ct);
        }
        catch (Exception ex) when (IsStorageFailure(ex, context.RequestAborted))
        {
            _logger.LogWarning(
                ex,
                "Idempotency store unavailable for key {IdempotencyKey}.",
                idempotencyKey);

            context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            context.Response.Headers.RetryAfter = "5";
            await context.Response.WriteAsJsonAsync(new
            {
                error = "Purchases are temporarily unavailable. Please retry later."
            }, ct);
            return null;
        }
    }

    private static bool IsStorageFailure(Exception ex, CancellationToken requestAborted)
    {
        if (requestAborted.IsCancellationRequested)
        {
            return false;
        }

        return ex is RequestFailedException
            or HttpRequestException
            or TimeoutException
            or AggregateException
            or OperationCanceledException;
    }

    private static async Task<string> ComputeRequestHashAsync(HttpRequest request, CancellationToken ct)
    {
        request.EnableBuffering();
        request.Body.Position = 0;

        using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var prefix = Encoding.UTF8.GetBytes($"{request.Method}\n{request.Path.Value}\n");
        hasher.AppendData(prefix);

        var buffer = new byte[8192];
        int bytesRead;
        while ((bytesRead = await request.Body.ReadAsync(buffer, ct)) > 0)
        {
            hasher.AppendData(buffer, 0, bytesRead);
        }

        request.Body.Position = 0;

        return Convert.ToHexStringLower(hasher.GetHashAndReset());
    }

    private static bool IsApplicable(HttpRequest request)
    {
        return request.Method == HttpMethods.Post
               && request.Path.StartsWithSegments("/api/tickets/buy", StringComparison.OrdinalIgnoreCase);
    }
}