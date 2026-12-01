using Remind.Contracts;
using Remind.Domain;
using Remind.Infrastructure;

namespace Remind.Services;

public sealed class ReminderService
{
    private const int MaxPageSize = 100;
    private readonly IReminderRepository _repository;
    private readonly IClock _clock;
    private readonly ReminderValidator _validator;

    public ReminderService(IReminderRepository repository, IClock clock, ReminderValidator validator)
    {
        _repository = repository;
        _clock = clock;
        _validator = validator;
    }

    public Result<ReminderResponse> Create(string userId, CreateReminderRequest request)
    {
        IsUserIdValid(userId);
        var error = _validator.ValidateCreate(request);

        if (error is not null)
        {
            return Result<ReminderResponse>.Invalid(error);
        }

        var reminder = new Reminder
        {
            UserId = userId,
            Recipient = request.Recipient!.Trim(),
            Message = request.Message!.Trim(),
            DueAtUtc = request.DueAt.UtcDateTime,
            Recurrence = request.Recurrence,
            CreatedAtUtc = _clock.UtcNow
        };

        _repository.Add(reminder);
        return Result<ReminderResponse>.Ok(ReminderResponse.From(reminder));
    }

    public Result<PagedResponse<ReminderResponse>> List(string userId, int page, int pageSize)
    {
        if (page < 1)
        {
            return Result<PagedResponse<ReminderResponse>>.Invalid("Page must be greater than 0.");
        }

        if (pageSize < 1 || pageSize > MaxPageSize)
        {
            return Result<PagedResponse<ReminderResponse>>.Invalid($"PageSize must be between 1 and {MaxPageSize}.");
        }

        var ordered = _repository.ListForUser(userId)
            .Where(r => r.Status != ReminderStatus.Cancelled)
            .OrderBy(r => r.DueAtUtc)
            .ToList();
        
        var items = ordered
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(ReminderResponse.From)
            .ToList();

        return Result<PagedResponse<ReminderResponse>>.Ok(
            new PagedResponse<ReminderResponse>(items, page, pageSize, ordered.Count));
    }

    public Result<ReminderResponse> Get(string userId, Guid id)
    {
        IsUserIdValid(userId);
        var reminder = _repository.Find(id);
        return reminder is null || reminder.UserId != userId
            ? Result<ReminderResponse>.NotFound()
            : Result<ReminderResponse>.Ok(ReminderResponse.From(reminder));
    }

    public Result<ReminderResponse> Cancel(string userId, Guid id)
    {
        IsUserIdValid(userId);
        var reminder = _repository.Find(id);
        if (reminder is null || reminder.UserId != userId)
        {
            return Result<ReminderResponse>.NotFound();
        }

        if (reminder.Status != ReminderStatus.Pending)
        {
            return Result<ReminderResponse>.Conflict($"Reminder is already {reminder.Status}.");
        }

        reminder.Status = ReminderStatus.Cancelled;
        _repository.Update(reminder);
        return Result<ReminderResponse>.Ok(ReminderResponse.From(reminder));
    }

    public Result<ReminderResponse> Snooze(string userId, Guid id, SnoozeRequest request)
    {
        IsUserIdValid(userId);
        var reminder = _repository.Find(id);
        if (reminder is null || reminder.UserId != userId)
        {
            return Result<ReminderResponse>.NotFound();
        }

        if (reminder.Status != ReminderStatus.Pending)
        {
            return Result<ReminderResponse>.Conflict($"Reminder is already {reminder.Status}.");
        }

        if (request.Until.UtcDateTime <= _clock.UtcNow)
        {
            return Result<ReminderResponse>.Invalid("Until must be in the future.");
        }

        reminder.DueAtUtc = request.Until.UtcDateTime;
        _repository.Update(reminder);
        return Result<ReminderResponse>.Ok(ReminderResponse.From(reminder));
    }

    private static void IsUserIdValid(string userId)
    {
        if (string.IsNullOrWhiteSpace(userId))
        {
            throw new ArgumentException("UserId is required.", nameof(userId));
        }
    }
}
