using Remind.Domain;
using Remind.Infrastructure;

namespace Remind.Tests;

public sealed class FakeClock : IClock
{
    public FakeClock(DateTime utcNow) => UtcNow = utcNow;

    public DateTime UtcNow { get; set; }

    public void Advance(TimeSpan by) => UtcNow += by;
}

public sealed class RecordingSender : IReminderSender
{
    private readonly object _gate = new();
    private readonly List<Guid> _sent = new();

    public TimeSpan Delay { get; set; } = TimeSpan.Zero;

    public IReadOnlyList<Guid> Sent
    {
        get
        {
            lock (_gate)
            {
                return _sent.ToList();
            }
        }
    }

    public async Task SendAsync(Reminder reminder, CancellationToken cancellationToken)
    {
        if (Delay > TimeSpan.Zero)
        {
            await Task.Delay(Delay, cancellationToken);
        }

        lock (_gate)
        {
            _sent.Add(reminder.Id);
        }
    }
}
