using System.Globalization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;

namespace CloudTicketAzure.Infrastructure.Security;

public static class RateLimitingSetup
{
    public const int DefaultBuyPermitLimit = 10;
    public const int DefaultApiPermitLimit = 120;

    private static readonly TimeSpan Window = TimeSpan.FromMinutes(1);

    public static IServiceCollection AddCloudTicketRateLimiting(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        var configuredBuyLimit = configuration.GetValue<int?>("RateLimiting:BuyPermitLimit");
        var buyPermitLimit = configuredBuyLimit is > 0 ? configuredBuyLimit.Value : DefaultBuyPermitLimit;

        var configuredApiLimit = configuration.GetValue<int?>("RateLimiting:ApiPermitLimit");
        var apiPermitLimit = configuredApiLimit is > 0 ? configuredApiLimit.Value : DefaultApiPermitLimit;

        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

            options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
            {
                var path = context.Request.Path;

                if (HttpMethods.IsPost(context.Request.Method)
                    && path.StartsWithSegments("/api/tickets/buy", StringComparison.OrdinalIgnoreCase))
                {
                    var ip = GetClientIp(context);
                    return RateLimitPartition.GetFixedWindowLimiter(
                        partitionKey: $"buy:{ip}",
                        factory: _ => new FixedWindowRateLimiterOptions
                        {
                            PermitLimit = buyPermitLimit,
                            Window = Window,
                            QueueLimit = 0,
                            AutoReplenishment = true
                        });
                }

                if (path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase))
                {
                    var ip = GetClientIp(context);
                    return RateLimitPartition.GetFixedWindowLimiter(
                        partitionKey: $"api:{ip}",
                        factory: _ => new FixedWindowRateLimiterOptions
                        {
                            PermitLimit = apiPermitLimit,
                            Window = Window,
                            QueueLimit = 0,
                            AutoReplenishment = true
                        });
                }

                return RateLimitPartition.GetNoLimiter("unlimited");
            });

            options.OnRejected = async (context, cancellationToken) =>
            {
                var retryAfterSeconds = 60;
                if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
                {
                    retryAfterSeconds = Math.Max(1, (int)Math.Ceiling(retryAfter.TotalSeconds));
                }

                context.HttpContext.Response.StatusCode = StatusCodes.Status429TooManyRequests;
                context.HttpContext.Response.Headers.RetryAfter =
                    retryAfterSeconds.ToString(CultureInfo.InvariantCulture);

                await context.HttpContext.Response.WriteAsJsonAsync(
                    new { error = "Too many requests. Please retry later." },
                    cancellationToken);
            };
        });

        return services;
    }

    private static string GetClientIp(HttpContext context)
    {
        return context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
    }
}
