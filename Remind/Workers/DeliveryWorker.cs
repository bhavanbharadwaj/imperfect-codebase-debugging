using Remind.Services;

namespace Remind.Workers;

public sealed class DeliveryWorker : IHostedService, IDisposable
{
    private readonly DeliveryProcessor _processor;
    private readonly DeliveryOptions _options;
    private readonly ILogger<DeliveryWorker> _logger;
    private readonly CancellationTokenSource _stopping = new();
    private Timer? _timer;

    public DeliveryWorker(DeliveryProcessor processor, DeliveryOptions options, ILogger<DeliveryWorker> logger)
    {
        _processor = processor;
        _options = options;
        _logger = logger;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        var interval = TimeSpan.FromSeconds(_options.TickSeconds);
        _timer = new Timer(async _ => await TickAsync(), null, TimeSpan.Zero, interval);
        return Task.CompletedTask;
    }

    private async Task TickAsync()
    {
        try
        {
            await _processor.ProcessDueAsync(_stopping.Token);
        }
        catch (OperationCanceledException ex) when (_stopping.IsCancellationRequested)
        {
            _logger.LogError(ex, "Delivery tick failed");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Delivery tick failed");
        }
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        _stopping.Cancel();
        _timer?.Change(Timeout.Infinite, 0);
        return Task.CompletedTask;
    }

    public void Dispose()
    {
        _timer?.Dispose();
        _stopping.Dispose();
    }
}
