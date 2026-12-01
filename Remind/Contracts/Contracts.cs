using Remind.Domain;

namespace Remind.Contracts;

public sealed record CreateReminderRequest(
    string? Message,
    string? Recipient,
    DateTimeOffset DueAt,
    RecurrenceKind Recurrence = RecurrenceKind.None);

public sealed record SnoozeRequest(DateTimeOffset Until);

public sealed record ReminderResponse(
    Guid Id,
    string Recipient,
    string Message,
    DateTime DueAtUtc,
    RecurrenceKind Recurrence,
    ReminderStatus Status,
    int Attempts,
    DateTime? SentAtUtc)
{
    public static ReminderResponse From(Reminder r) =>
        new(r.Id, r.Recipient, r.Message, r.DueAtUtc, r.Recurrence, r.Status, r.Attempts, r.SentAtUtc);
}

public sealed record PagedResponse<T>(IReadOnlyList<T> Items, int Page, int PageSize, int Total);

public enum ResultStatus
{
    Ok,
    NotFound,
    Invalid,
    Conflict
}

public readonly record struct Result<T>(ResultStatus Status, T? Value, string? Error)
{
    public bool IsOk => Status == ResultStatus.Ok;

    public static Result<T> Ok(T value) => new(ResultStatus.Ok, value, null);
    public static Result<T> NotFound() => new(ResultStatus.NotFound, default, null);
    public static Result<T> Invalid(string error) => new(ResultStatus.Invalid, default, error);
    public static Result<T> Conflict(string error) => new(ResultStatus.Conflict, default, error);
}
