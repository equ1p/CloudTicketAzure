namespace CloudTicketAzure.Core.Interfaces
{
    public interface IServiceBusPublisher
    {
        Task PublishAsync(Guid messageId, string messageBody, string messageType);
    }
}
