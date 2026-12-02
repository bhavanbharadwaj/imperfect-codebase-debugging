using Microsoft.Extensions.Logging.Abstractions;
using Remind.Contracts;
using Remind.Domain;
using Remind.Infrastructure;
using Remind.Services;
using Xunit;

namespace Remind.Tests;

public sealed class PersistenceTests : IDisposable
{
    private static readonly DateTime Start = new(2026, 11, 30, 9, 0, 0, DateTimeKind.Utc);

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "remind-tests-" + Guid.NewGuid().ToString("N"));
    private readonly FakeClock _clock = new(Start);

    // A sub folder that does not exist yet, so the tests also cover creating it.
    private string StorePath => Path.Combine(_directory, "data", "reminders.json");

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    // Opening a new repository on the same file is what a restart looks like.
    private JsonFileReminderRepository Open() => new(StorePath);

    private static Reminder NewReminder(
        string message = "Stand-up", DateTime? due = null, RecurrenceKind recurrence = RecurrenceKind.None) => new()
    {
        UserId = "ana",
        Recipient = "ana@example.com",
        Message = message,
        DueAtUtc = due ?? Start.AddHours(1),
        Recurrence = recurrence,
        CreatedAtUtc = Start
    };

    private ReminderService ServiceFor(IReminderRepository repository) =>
        new(repository, _clock, new ReminderValidator(_clock));

    private DeliveryProcessor ProcessorFor(IReminderRepository repository, IReminderSender sender) =>
        new(repository, sender, _clock, new DeliveryOptions(), NullLogger<DeliveryProcessor>.Instance);

    [Fact]
    public void Reminder_survives_restart()
    {
        var original = NewReminder(recurrence: RecurrenceKind.Weekly);
        Open().Add(original);

        var restored = Open().Find(original.Id);

        Assert.NotNull(restored);
        Assert.Equal(original.UserId, restored!.UserId);
        Assert.Equal(original.Recipient, restored.Recipient);
        Assert.Equal(original.Message, restored.Message);
        Assert.Equal(original.DueAtUtc, restored.DueAtUtc);
        Assert.Equal(DateTimeKind.Utc, restored.DueAtUtc.Kind);
        Assert.Equal(original.CreatedAtUtc, restored.CreatedAtUtc);
        Assert.Equal(RecurrenceKind.Weekly, restored.Recurrence);
        Assert.Equal(ReminderStatus.Pending, restored.Status);
    }

    [Fact]
    public void Status_changes_survive_restart()
    {
        var toCancel = NewReminder("cancel me");
        var toSend = NewReminder("send me");
        var store = Open();
        store.Add(toCancel);
        store.Add(toSend);

        Assert.True(store.TryTransition(toCancel.Id, ReminderStatus.Pending, ReminderStatus.Cancelled));
        toSend.Status = ReminderStatus.Sent;
        toSend.SentAtUtc = Start.AddHours(2);
        toSend.Attempts = 2;
        store.Update(toSend);

        var restarted = Open();

        Assert.Equal(ReminderStatus.Cancelled, restarted.Find(toCancel.Id)!.Status);
        var restoredSent = restarted.Find(toSend.Id)!;
        Assert.Equal(ReminderStatus.Sent, restoredSent.Status);
        Assert.Equal(Start.AddHours(2), restoredSent.SentAtUtc);
        Assert.Equal(2, restoredSent.Attempts);
    }

    [Fact]
    public void Rejected_transition_changes_nothing_on_disk()
    {
        var reminder = NewReminder();
        var store = Open();
        store.Add(reminder);

        var changed = store.TryTransition(reminder.Id, ReminderStatus.Sent, ReminderStatus.Cancelled);

        Assert.False(changed);
        Assert.Equal(ReminderStatus.Pending, Open().Find(reminder.Id)!.Status);
    }

    [Fact]
    public void Reminder_that_was_being_sent_goes_back_to_pending_after_restart()
    {
        var reminder = NewReminder();
        var store = Open();
        store.Add(reminder);
        Assert.True(store.TryTransition(reminder.Id, ReminderStatus.Pending, ReminderStatus.Sending));

        var restarted = Open();

        Assert.Equal(ReminderStatus.Pending, restarted.Find(reminder.Id)!.Status);
        Assert.Single(restarted.GetDue(Start.AddHours(2)));
    }

    [Fact]
    public void Missing_file_starts_empty_and_is_created_on_first_write()
    {
        var store = Open();

        Assert.Empty(store.ListForUser("ana"));
        Assert.False(File.Exists(StorePath));

        store.Add(NewReminder());

        Assert.True(File.Exists(StorePath));
        Assert.False(File.Exists(StorePath + ".tmp"));
    }

    [Fact]
    public void Unreadable_file_stops_startup_and_is_left_untouched()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(StorePath)!);
        File.WriteAllText(StorePath, "{ this is not valid json");

        Assert.Throws<InvalidOperationException>(() => { Open(); });

        Assert.Equal("{ this is not valid json", File.ReadAllText(StorePath));
    }

    [Fact]
    public void Parallel_writes_all_reach_the_file()
    {
        var store = Open();

        Parallel.For(0, 40, i => store.Add(NewReminder($"m{i}")));

        Assert.Equal(40, Open().ListForUser("ana").Count);
    }

    [Fact]
    public async Task Sent_reminder_is_not_delivered_again_after_restart()
    {
        var reminder = NewReminder(due: Start.AddMinutes(-5));
        var store = Open();
        store.Add(reminder);
        var firstSender = new RecordingSender();
        await ProcessorFor(store, firstSender).ProcessDueAsync(CancellationToken.None);

        var restarted = Open();
        var secondSender = new RecordingSender();
        await ProcessorFor(restarted, secondSender).ProcessDueAsync(CancellationToken.None);

        Assert.Equal(new[] { reminder.Id }, firstSender.Sent);
        Assert.Empty(secondSender.Sent);
        Assert.Equal(ReminderStatus.Sent, restarted.Find(reminder.Id)!.Status);
    }

    [Fact]
    public async Task Next_occurrence_of_a_repeating_reminder_survives_restart()
    {
        var due = Start.AddMinutes(-5);
        Open().Add(NewReminder(due: due, recurrence: RecurrenceKind.Daily));
        var store = Open();
        await ProcessorFor(store, new RecordingSender()).ProcessDueAsync(CancellationToken.None);

        var pending = Open().ListForUser("ana").Where(r => r.Status == ReminderStatus.Pending).ToList();

        Assert.Single(pending);
        Assert.Equal(due.AddDays(1), pending[0].DueAtUtc);
    }

    [Fact]
    public void Cancelled_reminder_stays_cancelled_and_owned_through_the_service_after_restart()
    {
        var request = new CreateReminderRequest(
            "Stand-up", "ana@example.com", new DateTimeOffset(Start.AddHours(1), TimeSpan.Zero));
        var before = ServiceFor(Open());
        var id = before.Create("ana", request).Value!.Id;
        Assert.True(before.Cancel("ana", id).IsOk);

        var after = ServiceFor(Open());

        Assert.Equal(ReminderStatus.Cancelled, after.Get("ana", id).Value!.Status);
        Assert.Equal(0, after.List("ana", 1, 20).Value!.Total);
        Assert.Equal(ResultStatus.NotFound, after.Get("ben", id).Status);
    }
}
