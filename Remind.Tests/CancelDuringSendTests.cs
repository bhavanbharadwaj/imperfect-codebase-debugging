using Microsoft.Extensions.Logging.Abstractions;
using Remind.Contracts;
using Remind.Domain;
using Remind.Infrastructure;
using Remind.Services;
using Xunit;

namespace Remind.Tests;

public sealed class GatedSender : IReminderSender
{
    private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task Started => _started.Task;
    public int Calls { get; private set; }

    public void Release() => _release.TrySetResult();

    public async Task SendAsync(Reminder reminder, CancellationToken cancellationToken)
    {
        Calls++;
        _started.TrySetResult();
        await _release.Task.WaitAsync(cancellationToken);
    }
}

public sealed class CancelDuringSendTests
{
    private static readonly DateTime Start = new(2026, 11, 30, 9, 0, 0, DateTimeKind.Utc);

    private readonly FakeClock _clock = new(Start);
    private readonly InMemoryReminderRepository _repository = new();
    private readonly GatedSender _sender = new();
    private readonly DeliveryProcessor _processor;
    private readonly ReminderService _service;

    public CancelDuringSendTests()
    {
        _processor = new DeliveryProcessor(
            _repository, _sender, _clock, new DeliveryOptions(), NullLogger<DeliveryProcessor>.Instance);
        _service = new ReminderService(_repository, _clock, new ReminderValidator(_clock));
    }

    private Reminder SeedDue()
    {
        var reminder = new Reminder
        {
            UserId = "ana",
            Recipient = "ana@example.com",
            Message = "Stand-up",
            DueAtUtc = Start.AddMinutes(-5),
            CreatedAtUtc = Start.AddDays(-1)
        };
        _repository.Add(reminder);
        return reminder;
    }

    [Fact]
    public async Task Cancel_while_sending_is_rejected_and_status_stays_sent()
    {
        var reminder = SeedDue();

        var tick = _processor.ProcessDueAsync(CancellationToken.None);
        await _sender.Started;

        var cancel = _service.Cancel("ana", reminder.Id);

        _sender.Release();
        await tick;

        Assert.Equal(ResultStatus.Conflict, cancel.Status);
        Assert.Equal(ReminderStatus.Sent, reminder.Status);
    }

    [Fact]
    public async Task Cancel_before_delivery_prevents_the_send()
    {
        var reminder = SeedDue();

        var cancel = _service.Cancel("ana", reminder.Id);
        var tick = _processor.ProcessDueAsync(CancellationToken.None);
        _sender.Release();
        await tick;

        Assert.True(cancel.IsOk);
        Assert.Equal(0, _sender.Calls);
        Assert.Equal(ReminderStatus.Cancelled, reminder.Status);
    }

    [Fact]
    public async Task Shutdown_during_send_returns_reminder_to_pending()
    {
        var reminder = SeedDue();
        using var cts = new CancellationTokenSource();

        var tick = _processor.ProcessDueAsync(cts.Token);
        await _sender.Started;
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => tick);
        Assert.Equal(ReminderStatus.Pending, reminder.Status);
    }
}
