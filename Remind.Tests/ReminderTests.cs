using Microsoft.Extensions.Logging.Abstractions;
using Remind.Contracts;
using Remind.Domain;
using Remind.Infrastructure;
using Remind.Services;
using Xunit;

namespace Remind.Tests;

public sealed class ReminderServiceTests
{
    private static readonly DateTime Start = new(2026, 11, 30, 9, 0, 0, DateTimeKind.Utc);

    private readonly FakeClock _clock = new(Start);
    private readonly InMemoryReminderRepository _repository = new();
    private readonly ReminderService _service;

    public ReminderServiceTests()
    {
        _service = new ReminderService(_repository, _clock, new ReminderValidator(_clock));
    }

    private static CreateReminderRequest Request(DateTime dueUtc, string message = "Stand-up", RecurrenceKind recurrence = RecurrenceKind.None) =>
        new(message, "ana@example.com", new DateTimeOffset(dueUtc, TimeSpan.Zero), recurrence);

    [Fact]
    public void Create_returns_pending_reminder()
    {
        var result = _service.Create("ana", Request(Start.AddHours(1)));

        Assert.True(result.IsOk);
        Assert.Equal(ReminderStatus.Pending, result.Value!.Status);
        Assert.Equal(Start.AddHours(1), result.Value.DueAtUtc);
    }

    [Fact]
    public void Create_rejects_due_date_in_the_past()
    {
        var result = _service.Create("ana", Request(Start.AddMinutes(-1)));

        Assert.Equal(ResultStatus.Invalid, result.Status);
    }

    [Fact]
    public void Create_rejects_blank_message()
    {
        var result = _service.Create("ana", Request(Start.AddHours(1), message: "   "));

        Assert.Equal(ResultStatus.Invalid, result.Status);
    }

    [Fact]
    public void List_returns_only_the_callers_reminders()
    {
        _service.Create("ana", Request(Start.AddHours(1)));
        _service.Create("ben", Request(Start.AddHours(2)));

        var page = _service.List("ana", 1, 20).Value!;

        Assert.Single(page.Items);
        Assert.Equal(1, page.Total);
    }

    [Fact]
    public void List_pages_results_in_due_order()
    {
        for (var i = 1; i <= 5; i++)
        {
            _service.Create("ana", Request(Start.AddHours(i), message: $"m{i}"));
        }

        var second = _service.List("ana", 2, 2).Value!;

        Assert.Equal(new[] { "m3", "m4" }, second.Items.Select(i => i.Message));
        Assert.Equal(5, second.Total);
    }

    [Fact]
    public void Cancel_marks_reminder_cancelled()
    {
        var created = _service.Create("ana", Request(Start.AddHours(1))).Value!;

        var result = _service.Cancel("ana", created.Id);

        Assert.True(result.IsOk);
        Assert.Equal(ReminderStatus.Cancelled, result.Value!.Status);
    }

    [Fact]
    public void Cancel_by_another_user_is_not_found()
    {
        var created = _service.Create("ana", Request(Start.AddHours(1))).Value!;

        var result = _service.Cancel("ben", created.Id);

        Assert.Equal(ResultStatus.NotFound, result.Status);
    }

    [Fact]
    public void Snooze_moves_due_time()
    {
        var created = _service.Create("ana", Request(Start.AddHours(1))).Value!;

        var result = _service.Snooze("ana", created.Id, new SnoozeRequest(new DateTimeOffset(Start.AddHours(3), TimeSpan.Zero)));

        Assert.Equal(Start.AddHours(3), result.Value!.DueAtUtc);
    }
}

public sealed class DeliveryProcessorTests
{
    private static readonly DateTime Start = new(2026, 11, 30, 9, 0, 0, DateTimeKind.Utc);

    private readonly FakeClock _clock = new(Start);
    private readonly InMemoryReminderRepository _repository = new();
    private readonly RecordingSender _sender = new();
    private readonly DeliveryProcessor _processor;

    public DeliveryProcessorTests()
    {
        _processor = new DeliveryProcessor(
            _repository, _sender, _clock, new DeliveryOptions(), NullLogger<DeliveryProcessor>.Instance);
    }

    private Reminder Seed(DateTime due, RecurrenceKind recurrence = RecurrenceKind.None)
    {
        var reminder = new Reminder
        {
            UserId = "ana",
            Recipient = "ana@example.com",
            Message = "Stand-up",
            DueAtUtc = due,
            Recurrence = recurrence,
            CreatedAtUtc = Start.AddDays(-1)
        };
        _repository.Add(reminder);
        return reminder;
    }

    [Fact]
    public async Task Due_reminder_is_delivered_and_marked_sent()
    {
        var reminder = Seed(Start.AddMinutes(-5));

        var delivered = await _processor.ProcessDueAsync(CancellationToken.None);

        Assert.Equal(1, delivered);
        Assert.Equal(ReminderStatus.Sent, reminder.Status);
        Assert.Equal(new[] { reminder.Id }, _sender.Sent);
    }

    [Fact]
    public async Task Future_reminder_is_not_delivered()
    {
        Seed(Start.AddMinutes(5));

        var delivered = await _processor.ProcessDueAsync(CancellationToken.None);

        Assert.Equal(0, delivered);
        Assert.Empty(_sender.Sent);
    }

    [Fact]
    public async Task Sent_reminder_is_not_delivered_twice()
    {
        Seed(Start.AddMinutes(-5));

        await _processor.ProcessDueAsync(CancellationToken.None);
        await _processor.ProcessDueAsync(CancellationToken.None);

        Assert.Single(_sender.Sent);
    }

    [Fact]
    public async Task Daily_reminder_schedules_the_next_occurrence()
    {
        var reminder = Seed(Start, RecurrenceKind.Daily);

        await _processor.ProcessDueAsync(CancellationToken.None);

        var next = _repository.ListForUser("ana").Single(r => r.Status == ReminderStatus.Pending);
        Assert.Equal(reminder.DueAtUtc.AddDays(1), next.DueAtUtc);
    }
}
