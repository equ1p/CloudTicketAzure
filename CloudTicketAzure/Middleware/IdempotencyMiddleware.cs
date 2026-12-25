using System.Text.RegularExpressions;
using CloudTicketAzure.Core.Interfaces;

namespace CloudTicketAzure.Middleware;

public partial class IdempotencyMiddleware
{
    private readonly RequestDelegate _next;
    private readonly ILogger<IdempotencyMiddleware> _logger;

    public IdempotencyMiddleware(RequestDelegate next, ILogger<IdempotencyMiddleware> logger)
    {
        _next = next;
        _logger = logger;
    }

    [GeneratedRegex(@"\A[A-Za-z0-9_-]{8,128}\z", RegexOptions.CultureInvariant)]
    private static partial Regex ValidIdempotencyKeyRegex();

    public async Task InvokeAsync(HttpContext context, IIdempotencyService idempotencyService)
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

        var cachedResponse = await idempotencyService.GetCachedResponseAsync(idempotencyKey);

        if (cachedResponse is not null)
        {
            context.Response.StatusCode = 200;
            context.Response.ContentType = "application/json";
            await context.Response.WriteAsync(cachedResponse);
            return;
        }

        var originalBodyStream = context.Response.Body;
        using var memoryStream = new MemoryStream();
        context.Response.Body = memoryStream;

        try
        {
            await _next(context);

            memoryStream.Position = 0;
            var responseBody = await new StreamReader(memoryStream).ReadToEndAsync();

            if (context.Response.StatusCode >= 200 && context.Response.StatusCode < 300)
            {
                try
                {
                    await idempotencyService.SaveResponseAsync(
                        idempotencyKey, responseBody, context.Response.StatusCode);
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !context.RequestAborted.IsCancellationRequested)
                {
                    _logger.LogWarning(
                        ex,
                        "Failed to cache idempotent response for key {IdempotencyKey}.",
                        idempotencyKey);
                }
            }

            memoryStream.Position = 0;
            await memoryStream.CopyToAsync(originalBodyStream);
        }
        finally
        {
            context.Response.Body = originalBodyStream;
        }
    }

    private static bool IsApplicable(HttpRequest request)
    {
        return request.Method == HttpMethods.Post
               && request.Path.StartsWithSegments("/api/tickets/buy", StringComparison.OrdinalIgnoreCase);
    }
}