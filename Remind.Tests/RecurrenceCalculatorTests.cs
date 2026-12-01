using Remind.Domain;
using Remind.Services;
using Xunit;

namespace Remind.Tests;

public sealed class RecurrenceCalculatorTests
{
    private static readonly DateTime Due = new(2026, 11, 30, 9, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Daily_keeps_the_scheduled_time_when_delivery_is_late()
    {
        var next = RecurrenceCalculator.NextOccurrence(RecurrenceKind.Daily, Due, Due.AddSeconds(40));

        Assert.Equal(Due.AddDays(1), next);
    }

    [Fact]
    public void Weekly_keeps_the_scheduled_time_when_delivery_is_late()
    {
        var next = RecurrenceCalculator.NextOccurrence(RecurrenceKind.Weekly, Due, Due.AddMinutes(3));

        Assert.Equal(Due.AddDays(7), next);
    }

    [Fact]
    public void Daily_after_downtime_skips_missed_days_and_stays_in_the_future()
    {
        var deliveredAt = Due.AddDays(3).AddSeconds(40);

        var next = RecurrenceCalculator.NextOccurrence(RecurrenceKind.Daily, Due, deliveredAt);

        Assert.Equal(Due.AddDays(4), next);
    }

    [Fact]
    public void None_has_no_next_occurrence()
    {
        Assert.Null(RecurrenceCalculator.NextOccurrence(RecurrenceKind.None, Due, Due));
    }
}
