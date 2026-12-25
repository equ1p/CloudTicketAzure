using Microsoft.AspNetCore.Http.Features;

namespace CloudTicketAzure.Middleware;

public sealed class RequestBodyLimitMiddleware
{
    public const long MaxApiBodyBytes = 64 * 1024;

    private readonly RequestDelegate _next;

    public RequestBodyLimitMiddleware(RequestDelegate next)
    {
        _next = next;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        if (!context.Request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase))
        {
            await _next(context);
            return;
        }

        var maxBodySizeFeature = context.Features.Get<IHttpMaxRequestBodySizeFeature>();
        if (maxBodySizeFeature is not null && !maxBodySizeFeature.IsReadOnly)
        {
            maxBodySizeFeature.MaxRequestBodySize = MaxApiBodyBytes;
        }

        if (context.Request.ContentLength is > MaxApiBodyBytes)
        {
            await WritePayloadTooLargeAsync(context);
            return;
        }

        try
        {
            await _next(context);
        }
        catch (BadHttpRequestException ex) when (ex.StatusCode == StatusCodes.Status413PayloadTooLarge
                                                 && !context.Response.HasStarted)
        {
            await WritePayloadTooLargeAsync(context);
        }
    }

    private static Task WritePayloadTooLargeAsync(HttpContext context)
    {
        context.Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
        return context.Response.WriteAsJsonAsync(
            new { error = "Request body is too large." },
            context.RequestAborted);
    }
}
