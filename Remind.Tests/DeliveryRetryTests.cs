using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Remind.Domain;
using Remind.Infrastructure;
using Remind.Services;
using Xunit;

namespace Remind.Tests;

// Plays a list of outcomes: an exception means "fail this call", null means "succeed".
// After the list runs out, every call succeeds.
public sealed class ScriptedSender : IReminderSender
{
    private readonly Queue<Exception?> _script;

    public ScriptedSender(params Exception?[] script) => _script = new Queue<Exception?>(script);

    public int Calls { get; private set; }

    public Task SendAsync(Reminder reminder, CancellationToken cancellationToken)
    {
        Calls++;
        var next = _script.Count > 0 ? _script.Dequeue() : null;
        return next is null ? Task.CompletedTask : Task.FromException(next);
    }
}

// Records every wait Polly asks for and finishes it at once, so tests never really sleep.
// With FireImmediately = false the wait never finishes on its own, so a test can cancel during it.
public sealed class RecordingTimeProvider : TimeProvider
{
    private readonly List<TimeSpan> _delays = new();

    public bool FireImmediately { get; set; } = true;

    public IReadOnlyList<TimeSpan> Delays
    {
        get
        {
            lock (_delays)
            {
                return _delays.ToList();
            }
        }
    }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        if (dueTime != Timeout.InfiniteTimeSpan)
        {
            lock (_delays)
            {
                _delays.Add(dueTime);
            }

            if (FireImmediately)
            {
                ThreadPool.QueueUserWorkItem(_ => callback(state));
            }
        }

        return new NoOpTimer();
    }

    private sealed class NoOpTimer : ITimer
    {
        public bool Change(TimeSpan dueTime, TimeSpan period) => true;

        public void Dispose()
        {
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}

public sealed class DeliveryRetryTests
{
    private static readonly DateTime Start = new(2026, 11, 30, 9, 0, 0, DateTimeKind.Utc);
    private static readonly TimeSpan Base = TimeSpan.FromMilliseconds(100);

    private readonly FakeClock _clock = new(Start);
    private readonly InMemoryReminderRepository _repository = new();
    private readonly RecordingTimeProvider _time = new();

    // Jitter is off so the waits can be compared exactly. MaxTransientRetries keeps its default (2).
    private static DeliveryOptions Options() => new() { RetryBaseDelayMilliseconds = 100, RetryJitter = false };

    private DeliveryProcessor ProcessorFor(IReminderSender sender, ILogger<DeliveryProcessor>? logger = null) =>
        new(_repository, sender, _clock, Options(), logger ?? NullLogger<DeliveryProcessor>.Instance, _time);

    private Reminder SeedDue(string recipient = "ana@example.com", string message = "Stand-up")
    {
        var reminder = new Reminder
        {
            UserId = "ana",
            Recipient = recipient,
            Message = message,
            DueAtUtc = Start.AddMinutes(-5),
            CreatedAtUtc = Start.AddDays(-1)
        };
        _repository.Add(reminder);
        return reminder;
    }

    private static TransientDeliveryException Transient() => new("Provider busy");

    [Fact]
    public async Task Transient_failure_is_retried_and_the_reminder_is_delivered()
    {
        var reminder = SeedDue();
        var sender = new ScriptedSender(Transient(), null);

        var delivered = await ProcessorFor(sender).ProcessDueAsync(CancellationToken.None);

        Assert.Equal(1, delivered);
        Assert.Equal(ReminderStatus.Sent, reminder.Status);
        Assert.Equal(2, sender.Calls);
        Assert.Equal(2, reminder.Attempts);
        Assert.Equal(new[] { Base }, _time.Delays);
    }

    [Fact]
    public async Task Transient_failures_are_retried_only_twice_with_exponential_backoff()
    {
        var reminder = SeedDue();
        var sender = new ScriptedSender(Transient(), Transient(), Transient(), Transient(), Transient());

        var delivered = await ProcessorFor(sender).ProcessDueAsync(CancellationToken.None);

        // One real call plus two retries. The first call is attempt 1, not a retry.
        Assert.Equal(0, delivered);
        Assert.Equal(3, sender.Calls);
        Assert.Equal(3, reminder.Attempts);
        Assert.Equal(new[] { Base, Base * 2 }, _time.Delays);
        Assert.Equal(ReminderStatus.Failed, reminder.Status);
    }

    [Fact]
    public async Task Reminder_that_failed_after_retries_is_not_sent_again_on_the_next_tick()
    {
        SeedDue();
        var sender = new ScriptedSender(Transient(), Transient(), Transient(), Transient(), Transient());
        var processor = ProcessorFor(sender);

        await processor.ProcessDueAsync(CancellationToken.None);
        await processor.ProcessDueAsync(CancellationToken.None);

        Assert.Equal(3, sender.Calls);
    }

    [Fact]
    public async Task Failure_that_is_not_transient_is_not_retried()
    {
        var reminder = SeedDue();
        var sender = new ScriptedSender(new InvalidOperationException("Bad request"));

        await ProcessorFor(sender).ProcessDueAsync(CancellationToken.None);

        // Same as before this change: one call, then back to Pending for the next tick.
        Assert.Equal(1, sender.Calls);
        Assert.Equal(1, reminder.Attempts);
        Assert.Empty(_time.Delays);
        Assert.Equal(ReminderStatus.Pending, reminder.Status);
    }

    [Fact]
    public async Task A_reminder_that_keeps_failing_does_not_block_the_next_one()
    {
        var failing = SeedDue(message: "failing");
        var good = new Reminder
        {
            UserId = "ana",
            Recipient = "ana@example.com",
            Message = "good",
            DueAtUtc = Start.AddMinutes(-1),
            CreatedAtUtc = Start.AddDays(-1)
        };
        _repository.Add(good);
        var sender = new ScriptedSender(Transient(), Transient(), Transient());

        await ProcessorFor(sender).ProcessDueAsync(CancellationToken.None);

        Assert.Equal(ReminderStatus.Failed, failing.Status);
        Assert.Equal(ReminderStatus.Sent, good.Status);
        Assert.Equal(1, good.Attempts);
    }

    [Fact]
    public async Task Shutdown_during_a_retry_wait_returns_the_reminder_to_pending()
    {
        var reminder = SeedDue();
        _time.FireImmediately = false;
        using var cts = new CancellationTokenSource();
        var processor = ProcessorFor(new ScriptedSender(Transient()));

        var tick = processor.ProcessDueAsync(cts.Token);
        Assert.True(await Task.Run(() => SpinWait.SpinUntil(() => _time.Delays.Count == 1, TimeSpan.FromSeconds(5))));
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => tick);
        Assert.Equal(ReminderStatus.Pending, reminder.Status);
    }

    [Fact]
    public async Task Retry_logs_do_not_contain_recipient_or_message()
    {
        var logger = new CapturingLogger<DeliveryProcessor>();
        var reminder = SeedDue(recipient: "secret.person@example.com", message: "private message text");
        var sender = new ScriptedSender(Transient(), null);

        await ProcessorFor(sender, logger).ProcessDueAsync(CancellationToken.None);

        Assert.Contains(logger.Lines, line => line.Contains("retry 1") && line.Contains(reminder.Id.ToString()));
        Assert.All(logger.Lines, line =>
        {
            Assert.DoesNotContain("secret.person@example.com", line);
            Assert.DoesNotContain("private message text", line);
        });
    }

    [Fact]
    public async Task Zero_retries_setting_means_one_call_and_no_waiting()
    {
        var reminder = SeedDue();
        var sender = new ScriptedSender(Transient());
        var options = new DeliveryOptions { MaxTransientRetries = 0 };
        var processor = new DeliveryProcessor(
            _repository, sender, _clock, options, NullLogger<DeliveryProcessor>.Instance, _time);

        await processor.ProcessDueAsync(CancellationToken.None);

        Assert.Equal(1, sender.Calls);
        Assert.Equal(1, reminder.Attempts);
        Assert.Empty(_time.Delays);
    }

    [Fact]
    public async Task Simulated_provider_failure_is_transient()
    {
        var sender = new SimulatedReminderSender(
            new SenderOptions { DelayMilliseconds = 0, FailureRate = 1.0 },
            NullLogger<SimulatedReminderSender>.Instance);
        var reminder = SeedDue();

        await Assert.ThrowsAsync<TransientDeliveryException>(() => sender.SendAsync(reminder, CancellationToken.None));
    }
}
