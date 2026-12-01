using Remind.Domain;
using Remind.Infrastructure;

namespace Remind.Services;

public sealed class DeliveryOptions
{
    public int TickSeconds { get; set; } = 30;
    public int MaxAttempts { get; set; } = 3;
}

public sealed class DeliveryProcessor
{
    private readonly IReminderRepository _repository;
    private readonly IReminderSender _sender;
    private readonly IClock _clock;
    private readonly DeliveryOptions _options;
    private readonly ILogger<DeliveryProcessor> _logger;

    public DeliveryProcessor(
        IReminderRepository repository,
        IReminderSender sender,
        IClock clock,
        DeliveryOptions options,
        ILogger<DeliveryProcessor> logger)
    {
        _repository = repository;
        _sender = sender;
        _clock = clock;
        _options = options;
        _logger = logger;
    }

    public async Task<int> ProcessDueAsync(CancellationToken cancellationToken)
    {
        var now = _clock.UtcNow;
        var due = _repository.GetDue(now);
        var delivered = 0;

        foreach (var reminder in due)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (reminder.Status != ReminderStatus.Pending)
            {
                continue;
            }

            await DeliverAsync(reminder, cancellationToken);
            Interlocked.Increment(ref delivered);
        }

        if (delivered > 0)
        {
            _logger.LogInformation("Delivered {Count} reminders", delivered);
        }

        return delivered;
    }

    private async Task DeliverAsync(Reminder reminder, CancellationToken cancellationToken)
    {
        reminder.Attempts++;
        await _sender.SendAsync(reminder, cancellationToken);

        var deliveredAt = _clock.UtcNow;
        reminder.Status = ReminderStatus.Sent;
        reminder.SentAtUtc = deliveredAt;
        _repository.Update(reminder);

        var next = RecurrenceCalculator.NextOccurrence(reminder.Recurrence, reminder.DueAtUtc, deliveredAt);
        if (next is not null)
        {
            _repository.Add(new Reminder
            {
                UserId = reminder.UserId,
                Recipient = reminder.Recipient,
                Message = reminder.Message,
                DueAtUtc = next.Value,
                Recurrence = reminder.Recurrence,
                CreatedAtUtc = deliveredAt
            });
        }

        _logger.LogInformation(
            "Delivered reminder {ReminderId} to {Recipient}: {Message}",
            reminder.Id, reminder.Recipient, reminder.Message);
    }
}
