using System.Text.Json;
using CloudTicketAzure.Functions;
using Microsoft.Extensions.Logging.Abstractions;

namespace CloudTicketAzure.IntegrationTests.Functions;

public sealed class EmailSenderFunctionTests
{
    [Fact]
    public async Task Run_with_valid_payload_completes_successfully()
    {
        var function = new EmailSenderFunction(NullLogger<EmailSenderFunction>.Instance);
        var payload = JsonSerializer.Serialize(new
        {
            OrderId = Guid.NewGuid(),
            TicketId = Guid.NewGuid(),
            UserEmail = "john@example.com",
            EventName = "Ocean Elzy Concert",
            TotalAmount = 1500.00m
        });

        await function.Run(payload);
    }

    [Fact]
    public async Task Run_with_malformed_json_throws()
    {
        var function = new EmailSenderFunction(NullLogger<EmailSenderFunction>.Instance);

        await Assert.ThrowsAsync<JsonException>(() => function.Run("{ not valid json"));
    }

    [Fact]
    public async Task Run_with_payload_missing_OrderId_throws()
    {
        var function = new EmailSenderFunction(NullLogger<EmailSenderFunction>.Instance);
        var payload = JsonSerializer.Serialize(new
        {
            TicketId = Guid.NewGuid(),
            UserEmail = "john@example.com",
            EventName = "Ocean Elzy Concert",
            TotalAmount = 1500.00m
        });

        await Assert.ThrowsAsync<KeyNotFoundException>(() => function.Run(payload));
    }
}
