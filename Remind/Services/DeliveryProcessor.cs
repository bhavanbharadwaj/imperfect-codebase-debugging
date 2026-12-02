using Polly;
using Polly.Retry;
using Remind.Domain;
using Remind.Infrastructure;

namespace Remind.Services;

public sealed class DeliveryOptions
{
    public int TickSeconds { get; set; } = 30;
    public int MaxAttempts { get; set; } = 3;

    // Extra calls after the first one, only for TransientDeliveryException. The first call is attempt 1,
    // so 2 retries means at most 3 calls per delivery.
    public int MaxTransientRetries { get; set; } = 2;

    // Wait before the first retry. It doubles for each further retry (500 ms, then 1000 ms).
    public int RetryBaseDelayMilliseconds { get; set; } = 500;

    // Random spread on each wait so many failing reminders don't retry at the same moment.
    public bool RetryJitter { get; set; } = true;
}

public sealed class DeliveryProcessor
{
    private readonly IReminderRepository _repository;
    private readonly IReminderSender _sender;
    private readonly IClock _clock;
    private readonly DeliveryOptions _options;
    private readonly ILogger<DeliveryProcessor> _logger;
    private readonly SemaphoreSlim _tickGate = new(1, 1);
    private readonly ResiliencePipeline _sendPipeline;

    private static readonly ResiliencePropertyKey<Guid> ReminderIdKey = new("reminder-id");

    // timeProvider is only for the retry waits (Polly needs one). Tests pass a fake so they don't really wait.
    public DeliveryProcessor(
        IReminderRepository repository,
        IReminderSender sender,
        IClock clock,
        DeliveryOptions options,
        ILogger<DeliveryProcessor> logger,
        TimeProvider? timeProvider = null)
    {
        _repository = repository;
        _sender = sender;
        _clock = clock;
        _options = options;
        _logger = logger;
        _sendPipeline = BuildSendPipeline(options, logger, timeProvider);
    }

    private static ResiliencePipeline BuildSendPipeline(
        DeliveryOptions options, ILogger<DeliveryProcessor> logger, TimeProvider? timeProvider)
    {
        // Polly rejects 0 retries, so "no retries" is an empty pipeline: one call and nothing else.
        if (options.MaxTransientRetries <= 0)
        {
            return ResiliencePipeline.Empty;
        }

        var builder = new ResiliencePipelineBuilder();
        if (timeProvider is not null)
        {
            builder.TimeProvider = timeProvider;
        }

        return builder
            .AddRetry(new RetryStrategyOptions
            {
                // Only temporary provider failures are retried here. Everything else fails the call at once.
                ShouldHandle = new PredicateBuilder().Handle<TransientDeliveryException>(),
                MaxRetryAttempts = options.MaxTransientRetries,
                BackoffType = DelayBackoffType.Exponential,
                Delay = TimeSpan.FromMilliseconds(Math.Max(0, options.RetryBaseDelayMilliseconds)),
                UseJitter = options.RetryJitter,
                // Runs only when a retry will happen. The last failure is logged by RecordFailure.
                // Log the id only: recipient and message are personal data.
                OnRetry = args =>
                {
                    args.Context.Properties.TryGetValue(ReminderIdKey, out var reminderId);
                    logger.LogWarning(args.Outcome.Exception,
                        "Transient delivery failure for reminder {ReminderId}; retry {Retry} in {DelayMs} ms",
                        reminderId, args.AttemptNumber + 1, (int)args.RetryDelay.TotalMilliseconds);
                    return default;
                }
            })
            .Build();
    }

    public async Task<int> ProcessDueAsync(CancellationToken cancellationToken)
    {
        // The timer fires every TickSeconds even if the previous tick is still sending.
        // Skip instead of queueing: anything still due is picked up by the next tick.
        if (!await _tickGate.WaitAsync(0, cancellationToken))
        {
            _logger.LogWarning("Previous delivery tick is still running; skipping this tick");
            return 0;
        }

        try
        {
            return await ProcessDueCoreAsync(cancellationToken);
        }
        finally
        {
            _tickGate.Release();
        }
    }

    private async Task<int> ProcessDueCoreAsync(CancellationToken cancellationToken)
    {
        var now = _clock.UtcNow;
        var due = _repository.GetDue(now);
        var delivered = 0;

        foreach (var reminder in due)
        {
            cancellationToken.ThrowIfCancellationRequested();

            // Claim the reminder before the slow send. Pending -> Sending is atomic, so Cancel
            // cannot succeed once sending has started and a second tick cannot send it again.
            if (!_repository.TryTransition(reminder.Id, ReminderStatus.Pending, ReminderStatus.Sending))
            {
                continue;
            }

            try
            {
                await DeliverAsync(reminder, cancellationToken);
                Interlocked.Increment(ref delivered);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // Shutdown mid-send: release the claim, otherwise the reminder stays in Sending forever.
                reminder.Status = ReminderStatus.Pending;
                _repository.Update(reminder);
                throw;
            }
            catch (Exception ex)
            {
                RecordFailure(reminder, ex);
            }
        }

        if (delivered > 0)
        {
            _logger.LogInformation("Delivered {Count} reminders", delivered);
        }

        return delivered;
    }

    private void RecordFailure(Reminder reminder, Exception ex)
    {
        if (reminder.Attempts >= _options.MaxAttempts)
        {
            reminder.Status = ReminderStatus.Failed;
            _repository.Update(reminder);
            _logger.LogError(ex,
                "Reminder {ReminderId} failed permanently after {Attempts} attempts",
                reminder.Id, reminder.Attempts);
            return;
        }

        _logger.LogWarning(ex,
            "Delivery attempt {Attempts} of {MaxAttempts} failed for reminder {ReminderId}; will retry",
            reminder.Attempts, _options.MaxAttempts, reminder.Id);
        reminder.Status = ReminderStatus.Pending;
        _repository.Update(reminder);
    }

    private async Task DeliverAsync(Reminder reminder, CancellationToken cancellationToken)
    {
        // Every real call to the provider counts as one attempt, so the first call is attempt 1 and
        // a retry is a further attempt. The pipeline repeats the call for transient failures only.
        var context = ResilienceContextPool.Shared.Get(cancellationToken);
        context.Properties.Set(ReminderIdKey, reminder.Id);
        try
        {
            await _sendPipeline.ExecuteAsync(async ctx =>
            {
                reminder.Attempts++;
                await _sender.SendAsync(reminder, ctx.CancellationToken);
            }, context);
        }
        finally
        {
            ResilienceContextPool.Shared.Return(context);
        }

        var deliveredAt = _clock.UtcNow;
        reminder.Status = ReminderStatus.Sent;
        reminder.SentAtUtc = deliveredAt;
        _repository.Update(reminder);

        var next = RecurrenceCalculator.NextOccurrence(reminder.Recurrence, reminder.DueAtUtc, deliveredAt);
        if (next is not null)
        {
            _repository.Add(new Reminder
            {
                UserId = reminder.UserId,
                Recipient = reminder.Recipient,
                Message = reminder.Message,
                DueAtUtc = next.Value,
                Recurrence = reminder.Recurrence,
                CreatedAtUtc = deliveredAt
            });
        }

        // Log the id only. Recipient and message are personal data and must not reach the logs.
        _logger.LogInformation("Delivered reminder {ReminderId}", reminder.Id);
    }
}
