using Microsoft.Extensions.Logging.Abstractions;
using Remind.Domain;
using Remind.Infrastructure;
using Remind.Services;
using Xunit;

namespace Remind.Tests;

public sealed class FailingSender : IReminderSender
{
    public Func<Reminder, bool> FailFor { get; set; } = _ => false;
    public int Calls { get; private set; }

    public Task SendAsync(Reminder reminder, CancellationToken cancellationToken)
    {
        Calls++;
        if (FailFor(reminder))
        {
            throw new InvalidOperationException($"Provider rejected reminder {reminder.Id}");
        }

        return Task.CompletedTask;
    }
}

public sealed class DeliveryFailureTests
{
    private static readonly DateTime Start = new(2026, 11, 30, 9, 0, 0, DateTimeKind.Utc);

    private readonly FakeClock _clock = new(Start);
    private readonly InMemoryReminderRepository _repository = new();
    private readonly FailingSender _sender = new();
    private readonly DeliveryProcessor _processor;

    public DeliveryFailureTests()
    {
        _processor = new DeliveryProcessor(
            _repository, _sender, _clock, new DeliveryOptions { MaxAttempts = 3 }, NullLogger<DeliveryProcessor>.Instance);
    }

    private Reminder Seed(string message, DateTime due)
    {
        var reminder = new Reminder
        {
            UserId = "ana",
            Recipient = "ana@example.com",
            Message = message,
            DueAtUtc = due,
            CreatedAtUtc = Start.AddDays(-1)
        };
        _repository.Add(reminder);
        return reminder;
    }

    [Fact]
    public async Task Failing_reminder_does_not_block_the_others()
    {
        Seed("bad", Start.AddMinutes(-10));
        var good = Seed("good", Start.AddMinutes(-5));
        _sender.FailFor = r => r.Message == "bad";

        var delivered = await _processor.ProcessDueAsync(CancellationToken.None);

        Assert.Equal(1, delivered);
        Assert.Equal(ReminderStatus.Sent, good.Status);
    }

    [Fact]
    public async Task Reminder_is_marked_failed_after_max_attempts()
    {
        var bad = Seed("bad", Start.AddMinutes(-10));
        _sender.FailFor = _ => true;

        for (var i = 0; i < 5; i++)
        {
            await _processor.ProcessDueAsync(CancellationToken.None);
        }

        Assert.Equal(ReminderStatus.Failed, bad.Status);
        Assert.Equal(3, bad.Attempts);
        Assert.Equal(3, _sender.Calls);
    }
}
