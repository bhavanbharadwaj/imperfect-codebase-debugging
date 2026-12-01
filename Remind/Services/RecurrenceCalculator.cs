using Remind.Domain;

namespace Remind.Services;

public static class RecurrenceCalculator
{
    public static DateTime? NextOccurrence(RecurrenceKind kind, DateTime scheduledUtc, DateTime deliveredAtUtc)
    {
        var stepDays = kind switch
        {
            RecurrenceKind.None => 0,
            RecurrenceKind.Daily => 1,
            RecurrenceKind.Weekly => 7,
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null)
        };

        if (stepDays == 0)
        {
            return null;
        }

        // Step from the scheduled time, not the delivery time, so late deliveries don't drift the schedule.
        // Keep stepping until the result is in the future, so downtime skips missed slots instead of replaying them.
        var next = scheduledUtc.AddDays(stepDays);
        while (next <= deliveredAtUtc)
        {
            next = next.AddDays(stepDays);
        }

        return next;
    }
}
