using Remind.Domain;

namespace Remind.Infrastructure;

public interface IReminderSender
{
    Task SendAsync(Reminder reminder, CancellationToken cancellationToken);
}

public sealed class SenderOptions
{
    public int DelayMilliseconds { get; set; } = 25;
    public double FailureRate { get; set; }
}

/// <summary>Stand-in for an email/SMS provider. Delivery is simulated.</summary>
public sealed class SimulatedReminderSender : IReminderSender
{
    private readonly SenderOptions _options;
    private readonly ILogger<SimulatedReminderSender> _logger;

    public SimulatedReminderSender(SenderOptions options, ILogger<SimulatedReminderSender> logger)
    {
        _options = options;
        _logger = logger;
    }

    public async Task SendAsync(Reminder reminder, CancellationToken cancellationToken)
    {
        await Task.Delay(_options.DelayMilliseconds, cancellationToken);

        if (_options.FailureRate > 0 && Random.Shared.NextDouble() < _options.FailureRate)
        {
            throw new InvalidOperationException($"Provider rejected reminder {reminder.Id}");
        }

        _logger.LogDebug("Provider accepted reminder {ReminderId}", reminder.Id);
    }
}
