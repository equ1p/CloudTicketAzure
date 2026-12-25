using System.Globalization;
using System.Text.Json;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging;

namespace CloudTicketAzure.Functions;

public class EmailSenderFunction
{
    private static readonly CultureInfo UkrainianCulture = CultureInfo.GetCultureInfo("uk-UA");

    private readonly ILogger<EmailSenderFunction> _logger;
    private readonly IEmailDeliveryLog _deliveryLog;

    public EmailSenderFunction(
        ILogger<EmailSenderFunction> logger,
        IEmailDeliveryLog deliveryLog)
    {
        _logger = logger;
        _deliveryLog = deliveryLog;
    }

    [Function("EmailSenderFunction")]
    public async Task Run(
        [ServiceBusTrigger("email-queue", Connection = "AzureServiceBusConnection")]
        string messageBody,
        CancellationToken cancellationToken = default)
    {
        _logger.LogInformation("Received message from email-queue");

        string? orderId = null;

        try
        {
            var eventData = JsonSerializer.Deserialize<JsonElement>(messageBody);

            orderId = eventData.GetProperty("OrderId").GetString();
            var userEmail = eventData.GetProperty("UserEmail").GetString();
            var eventName = eventData.GetProperty("EventName").GetString();
            var totalAmount = eventData.GetProperty("TotalAmount").GetDecimal();

            if (string.IsNullOrWhiteSpace(orderId))
            {
                throw new InvalidOperationException("OrderId is missing or empty.");
            }

            var claim = await _deliveryLog.TryClaimAsync(orderId, cancellationToken);
            if (claim == EmailDeliveryClaim.AlreadySent)
            {
                _logger.LogInformation(
                    "Email for order {OrderId} was already sent; skipping duplicate delivery.",
                    orderId);
                return;
            }

            if (claim == EmailDeliveryClaim.InProgress)
            {
                throw new InvalidOperationException(
                    $"Email delivery for order {orderId} is already in progress.");
            }

            try
            {
                await SendEmailAsync(orderId, userEmail, eventName, totalAmount, cancellationToken);
            }
            catch
            {
                try
                {
                    await _deliveryLog.ReleaseAsync(orderId, CancellationToken.None);
                }
                catch (Exception releaseEx)
                {
                    _logger.LogWarning(
                        releaseEx,
                        "Failed to release email delivery claim for order {OrderId}.",
                        orderId);
                }

                throw;
            }

            try
            {
                await _deliveryLog.MarkSentAsync(orderId, CancellationToken.None);
            }
            catch (Exception markEx)
            {
                _logger.LogWarning(
                    markEx,
                    "Email was sent for order {OrderId}, but failed to record sent status in delivery log.",
                    orderId);
            }
        }
        catch (Exception ex)
        {
            if (!string.IsNullOrWhiteSpace(orderId))
            {
                _logger.LogError(ex, "Error processing email for order {OrderId}.", orderId);
            }
            else
            {
                _logger.LogError(ex, "Error processing email queue message.");
            }

            throw;
        }
    }

    public static string FormatAmount(decimal amount) => amount.ToString("C", UkrainianCulture);

    protected virtual async Task SendEmailAsync(
        string orderId,
        string? userEmail,
        string? eventName,
        decimal totalAmount,
        CancellationToken cancellationToken)
    {
        _logger.LogInformation(
            "PDF ticket is being generated for order {OrderId}", orderId);
        await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken);

        var formattedAmount = FormatAmount(totalAmount);
        _logger.LogInformation(
            "Sending email to {Email}: " +
            "Ticket for {EventName}, amount {Amount}. " +
            "Order: {OrderId}",
            userEmail, eventName, formattedAmount, orderId);

        _logger.LogInformation("Email sent successfully for order {OrderId}.", orderId);
    }
}
