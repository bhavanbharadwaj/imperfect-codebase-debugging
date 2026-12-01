using Microsoft.Extensions.Logging;
using Remind.Domain;
using Remind.Infrastructure;
using Remind.Services;
using Xunit;

namespace Remind.Tests;

public sealed class CapturingLogger<T> : ILogger<T>
{
    private readonly List<string> _lines = new();

    public IReadOnlyList<string> Lines
    {
        get
        {
            lock (_lines)
            {
                return _lines.ToList();
            }
        }
    }

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(
        LogLevel logLevel, EventId eventId, TState state, Exception? exception,
        Func<TState, Exception?, string> formatter)
    {
        lock (_lines)
        {
            _lines.Add(formatter(state, exception));
        }
    }
}

public sealed class DeliveryLoggingTests
{
    private static readonly DateTime Start = new(2026, 11, 30, 9, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task Delivery_logs_do_not_contain_recipient_or_message()
    {
        var clock = new FakeClock(Start);
        var repository = new InMemoryReminderRepository();
        var logger = new CapturingLogger<DeliveryProcessor>();
        var processor = new DeliveryProcessor(
            repository, new RecordingSender(), clock, new DeliveryOptions(), logger);

        var reminder = new Reminder
        {
            UserId = "ana",
            Recipient = "secret.person@example.com",
            Message = "private message text",
            DueAtUtc = Start.AddMinutes(-5),
            CreatedAtUtc = Start.AddDays(-1)
        };
        repository.Add(reminder);

        await processor.ProcessDueAsync(CancellationToken.None);

        Assert.NotEmpty(logger.Lines);
        Assert.All(logger.Lines, line =>
        {
            Assert.DoesNotContain("secret.person@example.com", line);
            Assert.DoesNotContain("private message text", line);
        });
        Assert.Contains(logger.Lines, line => line.Contains(reminder.Id.ToString()));
    }
}
