using Remind.Http;
using Remind.Infrastructure;
using Remind.Services;
using Remind.Workers;

namespace Remind;

public static class Startup
{
    public static WebApplication Build(string[] args)
    {
        var builder = WebApplication.CreateBuilder(args);

        builder.Services.AddSingleton(builder.Configuration.GetSection("Delivery").Get<DeliveryOptions>() ?? new DeliveryOptions());
        builder.Services.AddSingleton(builder.Configuration.GetSection("Sender").Get<SenderOptions>() ?? new SenderOptions());
        builder.Services.AddSingleton(builder.Configuration.GetSection("Storage").Get<StorageOptions>() ?? new StorageOptions());
        builder.Services.AddSingleton<IClock, SystemClock>();
        builder.Services.AddSingleton<IReminderRepository>(sp =>
        {
            var path = sp.GetRequiredService<StorageOptions>().Path;
            return string.IsNullOrWhiteSpace(path)
                ? new InMemoryReminderRepository()
                : new JsonFileReminderRepository(Path.GetFullPath(path, builder.Environment.ContentRootPath));
        });
        builder.Services.AddSingleton<IReminderSender, SimulatedReminderSender>();
        builder.Services.AddSingleton<ReminderValidator>();
        builder.Services.AddSingleton<ReminderService>();
        builder.Services.AddSingleton<DeliveryProcessor>();
        builder.Services.AddHostedService<DeliveryWorker>();

        var app = builder.Build();
     
        app.MapGet("/health", () => Results.Ok(new { status = "ok" }));
        app.MapReminderEndpoints();

        return app;
    }
}
