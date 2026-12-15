using Application;
namespace EllamAPI;
public static class OpportunityEndpoints
{
    public static void MapOpportunityEndpoints(this WebApplication app)
    {
        var opportunities = app.MapGroup("/api/v1/opportunities").RequireAuthorization();
        opportunities.MapGet("/", async (OpportunityQueries queries, CancellationToken ct) => Results.Ok(await queries.List(ct)));
        opportunities.MapPost("/{id:guid}/stage", async (Guid id, OpportunityStageInput input, OpportunityCommands commands, CancellationToken ct) => await commands.Move(id, input, ct) is { } item ? Results.Ok(item) : Results.Conflict(new { error = "مرحله نامعتبر است، دلیل باخت لازم است یا فرصت تغییر کرده است." })).RequireAuthorization(policy => policy.RequireRole(AppRoles.Owner, AppRoles.Admin, AppRoles.Sales));
        opportunities.MapPost("/", async (OpportunityInput input, OpportunityCommands commands, CancellationToken ct) => OpportunityCommands.Validate(input) is { } error ? Results.BadRequest(new { error }) : await commands.Create(input, ct) is { } item ? Results.Ok(item) : Results.BadRequest(new { error = "محصول یا کسب‌وکار پیدا نشد." })).RequireAuthorization(policy => policy.RequireRole(AppRoles.Owner, AppRoles.Admin, AppRoles.Sales));
        opportunities.MapPut("/{id:guid}", async (Guid id, OpportunityInput input, OpportunityCommands commands, CancellationToken ct) => OpportunityCommands.Validate(input) is { } error ? Results.BadRequest(new { error }) : input.Revision is null or < 1 ? Results.BadRequest(new { error = "نسخه فرصت معتبر نیست." }) : await commands.Update(id, input, ct) is { } item ? Results.Ok(item) : Results.Conflict(new { error = "فرصت یا اطلاعات مرتبط تغییر کرده است." })).RequireAuthorization(policy => policy.RequireRole(AppRoles.Owner, AppRoles.Admin, AppRoles.Sales));
        opportunities.MapDelete("/{id:guid}", async (Guid id, int? revision, OpportunityCommands commands, CancellationToken ct) => revision is null or < 1 ? Results.BadRequest(new { error = "نسخه فرصت معتبر نیست." }) : await commands.Delete(id, revision.Value, ct) ? Results.NoContent() : Results.Conflict(new { error = "فرصت تغییر کرده یا قابل حذف نیست." })).RequireAuthorization(policy => policy.RequireRole(AppRoles.Owner, AppRoles.Admin));
    }
}
