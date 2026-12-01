namespace Remind.Domain;

public enum ReminderStatus
{
    Pending,
    Sent,
    Failed,
    Cancelled,
    Sending
}

public enum RecurrenceKind
{
    None,
    Daily,
    Weekly
}

public sealed class Reminder
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public required string UserId { get; init; }
    public required string Recipient { get; set; }
    public required string Message { get; set; }
    public DateTime DueAtUtc { get; set; }
    public RecurrenceKind Recurrence { get; set; }
    public ReminderStatus Status { get; set; } = ReminderStatus.Pending;
    public int Attempts { get; set; }
    public DateTime CreatedAtUtc { get; init; }
    public DateTime? SentAtUtc { get; set; }
}
