using Microsoft.Extensions.Logging.Abstractions;
using Remind.Domain;
using Remind.Infrastructure;
using Remind.Services;
using Xunit;

namespace Remind.Tests;

public sealed class DeliveryOverlapTests
{
    private static readonly DateTime Start = new(2026, 11, 30, 9, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task Overlapping_ticks_deliver_a_reminder_only_once()
    {
        var clock = new FakeClock(Start);
        var repository = new InMemoryReminderRepository();
        var sender = new RecordingSender { Delay = TimeSpan.FromMilliseconds(200) };
        var processor = new DeliveryProcessor(
            repository, sender, clock, new DeliveryOptions(), NullLogger<DeliveryProcessor>.Instance);

        repository.Add(new Reminder
        {
            UserId = "ana",
            Recipient = "ana@example.com",
            Message = "Stand-up",
            DueAtUtc = Start.AddMinutes(-5),
            CreatedAtUtc = Start.AddDays(-1)
        });

        var first = processor.ProcessDueAsync(CancellationToken.None);
        var second = processor.ProcessDueAsync(CancellationToken.None);
        await Task.WhenAll(first, second);

        Assert.Single(sender.Sent);
    }
}
