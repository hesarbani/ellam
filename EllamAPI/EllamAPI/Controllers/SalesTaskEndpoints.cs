using Application;
namespace EllamAPI;
public static class SalesTaskEndpoints
{
    public static void MapSalesTaskEndpoints(this WebApplication app)
    {
        var tasks = app.MapGroup("/api/v1/tasks").RequireAuthorization();
        tasks.MapGet("/", async (SalesTaskQueries queries, CancellationToken ct) => Results.Ok(await queries.List(ct)));
        tasks.MapPost("/", async (SalesTaskInput input, SalesTaskCommands commands, CancellationToken ct) => SalesTaskCommands.Validate(input) is { } error ? Results.BadRequest(new { error }) : await commands.Create(input, ct) is { } item ? Results.Ok(item) : Results.BadRequest(new { error = "فرصت مرتبط پیدا نشد یا بسته شده است." })).RequireAuthorization(policy => policy.RequireRole(AppRoles.Owner, AppRoles.Admin, AppRoles.Sales));
        tasks.MapPut("/{id:guid}", async (Guid id, SalesTaskInput input, SalesTaskCommands commands, CancellationToken ct) => SalesTaskCommands.Validate(input) is { } error ? Results.BadRequest(new { error }) : input.Revision is null or < 1 ? Results.BadRequest(new { error = "نسخه وظیفه معتبر نیست." }) : await commands.Update(id, input, ct) is { } item ? Results.Ok(item) : Results.Conflict(new { error = "وظیفه تغییر کرده یا قابل ویرایش نیست." })).RequireAuthorization(policy => policy.RequireRole(AppRoles.Owner, AppRoles.Admin, AppRoles.Sales));
        tasks.MapPost("/{id:guid}/complete", async (Guid id, TaskRevisionRequest input, SalesTaskCommands commands, CancellationToken ct) => await commands.Complete(id, input.Revision, ct) is { } item ? Results.Ok(item) : Results.Conflict(new { error = "وظیفه تغییر کرده یا قبلاً تکمیل شده است." })).RequireAuthorization(policy => policy.RequireRole(AppRoles.Owner, AppRoles.Admin, AppRoles.Sales));
        tasks.MapPost("/{id:guid}/start", async (Guid id, TaskRevisionRequest input, SalesTaskCommands commands, CancellationToken ct) => await commands.Start(id, input.Revision, ct) is { } item ? Results.Ok(item) : Results.Conflict(new { error = "وظیفه تغییر کرده یا قابل شروع نیست." })).RequireAuthorization(policy => policy.RequireRole(AppRoles.Owner, AppRoles.Admin, AppRoles.Sales));
        tasks.MapPost("/{id:guid}/cancel", async (Guid id, TaskRevisionRequest input, SalesTaskCommands commands, CancellationToken ct) => await commands.Cancel(id, input.Revision, ct) is { } item ? Results.Ok(item) : Results.Conflict(new { error = "وظیفه تغییر کرده یا قابل لغو نیست." })).RequireAuthorization(policy => policy.RequireRole(AppRoles.Owner, AppRoles.Admin, AppRoles.Sales));
        tasks.MapDelete("/{id:guid}", async (Guid id, int? revision, SalesTaskCommands commands, CancellationToken ct) => revision is null or < 1 ? Results.BadRequest(new { error = "نسخه وظیفه معتبر نیست." }) : await commands.Delete(id, revision.Value, ct) ? Results.NoContent() : Results.Conflict(new { error = "وظیفه تغییر کرده یا قابل حذف نیست." })).RequireAuthorization(policy => policy.RequireRole(AppRoles.Owner, AppRoles.Admin));
    }
}
public sealed record TaskRevisionRequest(int Revision);
