using Azure.Monitor.OpenTelemetry.AspNetCore;
using CloudTicketAzure.Core.Interfaces;
using CloudTicketAzure.Features.Tickets;
using CloudTicketAzure.Infrastructure;
using CloudTicketAzure.Infrastructure.Data;
using CloudTicketAzure.Infrastructure.Health;
using CloudTicketAzure.Infrastructure.Security;
using CloudTicketAzure.Infrastructure.Services;
using CloudTicketAzure.Middleware;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;

var builder = WebApplication.CreateBuilder(args);

builder.WebHost.ConfigureKestrel(options =>
{
    options.AddServerHeader = false;
});

builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    options.ForwardLimit = 1;
    options.KnownIPNetworks.Clear();
    options.KnownProxies.Clear();
});

builder.Services.AddHsts(options =>
{
    options.MaxAge = TimeSpan.FromDays(365);
    options.IncludeSubDomains = true;
});

builder.Services.AddCloudTicketRateLimiting(builder.Configuration);

builder.Services.AddControllers()
    .ConfigureApiBehaviorOptions(options =>
    {
        options.InvalidModelStateResponseFactory = context =>
        {
            var firstError = context.ModelState
                .Values
                .SelectMany(v => v.Errors)
                .Select(e => e.ErrorMessage)
                .FirstOrDefault(m => !string.IsNullOrWhiteSpace(m));

            return new BadRequestObjectResult(new
            {
                error = string.IsNullOrWhiteSpace(firstError) ? "Invalid request." : firstError
            });
        };
    });
builder.Services.AddOpenApi();

var appInsightsConnectionString = builder.Configuration["APPLICATIONINSIGHTS_CONNECTION_STRING"];
if (!string.IsNullOrWhiteSpace(appInsightsConnectionString))
{
    builder.Services.AddOpenTelemetry().UseAzureMonitor(options =>
    {
        options.ConnectionString = appInsightsConnectionString;
    });
}

// Database
builder.Services.AddDbContext<ApplicationDbContext>(options =>
    options.UseSqlServer(
        builder.Configuration.GetConnectionString("DefaultConnection"),
        sqlOptions => sqlOptions.EnableRetryOnFailure(
            maxRetryCount: 3,
            maxRetryDelay: TimeSpan.FromSeconds(5),
            errorNumbersToAdd: null)));

// Azure Clients (Table Storage, Service Bus, Managed Identity)
builder.Services.AddCloudTicketAzureClients(builder.Configuration);

builder.Services.AddSingleton<IdempotencyService>();
builder.Services.AddSingleton<IIdempotencyService>(sp => sp.GetRequiredService<IdempotencyService>());
builder.Services.AddSingleton<IServiceBusPublisher, ServiceBusPublisher>();

// Application Services
builder.Services.AddScoped<TicketService>();

// Background Services
builder.Services.AddHostedService<OutboxProcessor>();
builder.Services.AddHostedService<IdempotencyTableInitializer>();

// Health Checks
var healthCheckTimeout = TimeSpan.FromSeconds(3);
builder.Services.AddHealthChecks()
    .AddCheck<SqlHealthCheck>("sql", failureStatus: HealthStatus.Unhealthy, tags: null, timeout: healthCheckTimeout)
    .AddCheck<TableStorageHealthCheck>("tableStorage", failureStatus: HealthStatus.Degraded, tags: null, timeout: healthCheckTimeout)
    .AddCheck<ServiceBusHealthCheck>("serviceBus", failureStatus: HealthStatus.Degraded, tags: null, timeout: healthCheckTimeout);

// CORS
builder.Services.AddCors(options =>
{
    options.AddPolicy("AllowFrontend", policy =>
    {
        policy.WithOrigins("http://localhost:5173")
            .AllowAnyHeader()
            .AllowAnyMethod();
    });
});

var app = builder.Build();

if (app.Configuration.GetValue<bool>("Database:MigrateOnStartup"))
{
    app.Logger.LogInformation("Applying database migrations on startup.");
    try
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await db.Database.MigrateAsync();
        app.Logger.LogInformation("Database migrations applied successfully.");
    }
    catch (Exception ex)
    {
        app.Logger.LogCritical(ex, "Database migration on startup failed.");
        throw;
    }
}

app.UseForwardedHeaders();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}
else
{
    app.UseHsts();
}

app.UseHttpsRedirection();
app.UseMiddleware<SecurityHeadersMiddleware>();
app.UseDefaultFiles();
app.UseStaticFiles();
app.UseCors("AllowFrontend");
app.UseAuthorization();
app.UseMiddleware<RequestBodyLimitMiddleware>();
app.UseRateLimiter();
app.UseMiddleware<IdempotencyMiddleware>();
app.MapControllers();
app.MapHealthChecks("/health", new HealthCheckOptions
{
    ResultStatusCodes =
    {
        [HealthStatus.Healthy] = StatusCodes.Status200OK,
        [HealthStatus.Degraded] = StatusCodes.Status200OK,
        [HealthStatus.Unhealthy] = StatusCodes.Status503ServiceUnavailable
    },
    ResponseWriter = HealthCheckResponseWriter.WriteResponseAsync
});
app.MapFallback("/api/{**rest}", () => Results.NotFound(new { error = "Not found." }));
app.MapFallbackToFile("{*path:regex(^(?!api($|/)).*$)}", "index.html");

await app.RunAsync();

public partial class Program;
