using Remind.Domain;

namespace Remind.Services;

public static class RecurrenceCalculator
{
    public static DateTime? NextOccurrence(RecurrenceKind kind, DateTime scheduledUtc, DateTime deliveredAtUtc)
    {
        return kind switch
        {
            RecurrenceKind.None => null,
            RecurrenceKind.Daily => deliveredAtUtc.AddDays(1),
            RecurrenceKind.Weekly => deliveredAtUtc.AddDays(7),
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null)
        };
    }
}
