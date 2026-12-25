using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace CloudTicketAzure.Infrastructure.Health;

public static class HealthCheckResponseWriter
{
    public static Task WriteResponseAsync(HttpContext context, HealthReport report)
    {
        var checks = report.Entries.ToDictionary(
            entry => entry.Key,
            entry => new
            {
                status = entry.Value.Status.ToString(),
                durationMs = (long)Math.Round(entry.Value.Duration.TotalMilliseconds)
            });

        var payload = new
        {
            status = report.Status.ToString(),
            checks
        };

        return context.Response.WriteAsJsonAsync(payload, context.RequestAborted);
    }
}
