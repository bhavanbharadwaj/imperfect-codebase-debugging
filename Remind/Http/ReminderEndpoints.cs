using Remind.Contracts;
using Remind.Services;

namespace Remind.Http;

public static class ReminderEndpoints
{
    public const string UserHeader = "X-User-Id";

    public static IEndpointRouteBuilder MapReminderEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/reminders");

        group.MapPost("/", (HttpContext http, CreateReminderRequest request, ReminderService service) =>
        {
            if (!TryGetUser(http, out var userId)) return Results.Unauthorized();
            var result = service.Create(userId, request);
            return result.IsOk
                ? Results.Created($"/reminders/{result.Value!.Id}", result.Value)
                : ToHttp(result);
        });

        group.MapGet("/", (HttpContext http, ReminderService service, int? page, int? pageSize) =>
        {
            if (!TryGetUser(http, out var userId)) return Results.Unauthorized();
            return ToHttp(service.List(userId, page ?? 1, pageSize ?? 20));
        });

        group.MapGet("/{id:guid}", (HttpContext http, Guid id, ReminderService service) =>
        {
            if (!TryGetUser(http, out var userId)) return Results.Unauthorized();
            return ToHttp(service.Get(userId, id));
        });

        group.MapDelete("/{id:guid}", (HttpContext http, Guid id, ReminderService service) =>
        {
            if (!TryGetUser(http, out var userId)) return Results.Unauthorized();
            return ToHttp(service.Cancel(userId, id));
        });

        group.MapPost("/{id:guid}/snooze", (HttpContext http, Guid id, SnoozeRequest request, ReminderService service) =>
        {
            if (!TryGetUser(http, out var userId)) return Results.Unauthorized();
            return ToHttp(service.Snooze(userId, id, request));
        });

        return app;
    }

    private static bool TryGetUser(HttpContext http, out string userId)
    {
        userId = http.Request.Headers[UserHeader].ToString().Trim();
        return userId.Length > 0;
    }

    private static IResult ToHttp<T>(Result<T> result) => result.Status switch
    {
        ResultStatus.Ok => Results.Ok(result.Value),
        ResultStatus.NotFound => Results.NotFound(),
        ResultStatus.Invalid => Results.BadRequest(new { error = result.Error }),
        ResultStatus.Conflict => Results.Conflict(new { error = result.Error }),
        _ => Results.StatusCode(500)
    };
}
