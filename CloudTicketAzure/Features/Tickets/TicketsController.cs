using CloudTicketAzure.Infrastructure.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CloudTicketAzure.Features.Tickets;
[ApiController]
[Route("api/[controller]")]
public class TicketsController : ControllerBase
{
    private readonly TicketService _ticketService;
    private readonly ApplicationDbContext _context;

    public TicketsController(TicketService ticketService, ApplicationDbContext context)
    {
        _ticketService = ticketService;
        _context = context;
    }

    [HttpGet]
    public async Task<IActionResult> GetAll(
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        [FromQuery] bool? available = null,
        [FromQuery] string? search = null)
    {
        if (page < 1)
            return BadRequest(new { error = "page must be at least 1." });

        if (pageSize < 1 || pageSize > 100)
            return BadRequest(new { error = "pageSize must be between 1 and 100." });

        var trimmedSearch = search?.Trim();
        if (trimmedSearch is { Length: > 100 })
            return BadRequest(new { error = "search must be 100 characters or fewer." });

        var query = _context.Tickets.AsNoTracking();

        if (available == true)
            query = query.Where(t => !t.IsSold);
        else if (available == false)
            query = query.Where(t => t.IsSold);

        if (!string.IsNullOrEmpty(trimmedSearch))
        {
            var escapedSearch = trimmedSearch
                .Replace("\\", "\\\\")
                .Replace("%", "\\%")
                .Replace("_", "\\_")
                .Replace("[", "\\[");
            query = query.Where(t => EF.Functions.Like(t.EventName, $"%{escapedSearch}%", "\\"));
        }

        var totalCount = await query.CountAsync();
        var totalPages = totalCount == 0 ? 0 : (int)Math.Ceiling(totalCount / (double)pageSize);

        var offset = (long)(page - 1) * pageSize;
        if (offset > int.MaxValue)
        {
            return Ok(new
            {
                items = Array.Empty<object>(),
                page,
                pageSize,
                totalCount,
                totalPages
            });
        }

        var items = await query
            .OrderBy(t => t.EventName)
            .ThenBy(t => t.Id)
            .Skip((int)offset)
            .Take(pageSize)
            .Select(t => new
            {
                t.Id,
                t.EventName,
                t.Price,
                t.IsSold,
                t.UserId
            })
            .ToListAsync();

        return Ok(new
        {
            items,
            page,
            pageSize,
            totalCount,
            totalPages
        });
    }

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> GetById(Guid id)
    {
        var ticket = await _context.Tickets
            .AsNoTracking()
            .Where(t => t.Id == id)
            .Select(t => new
            {
                t.Id,
                t.EventName,
                t.Price,
                t.IsSold,
                BuyerName = t.User != null ? t.User.Name : null
            })
            .FirstOrDefaultAsync();

        if (ticket is null)
            return NotFound(new { error = "Ticket not found." });

        return Ok(ticket);
    }

    [HttpPost("buy")]
    public async Task<IActionResult> BuyTicket([FromBody] BuyTicketRequest request)
    {
        var (response, error, statusCode) = await _ticketService.BuyTicketAsync(request);

        if (response is not null)
            return Ok(response);

        return StatusCode(statusCode, new { error });
    }
}