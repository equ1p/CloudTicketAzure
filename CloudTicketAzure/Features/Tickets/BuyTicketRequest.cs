using CloudTicketAzure.Features.Common;

namespace CloudTicketAzure.Features.Tickets;

public class BuyTicketRequest
{
    [NotEmptyGuid]
    public Guid TicketId { get; set; }

    [NotEmptyGuid]
    public Guid UserId { get; set; }
}
