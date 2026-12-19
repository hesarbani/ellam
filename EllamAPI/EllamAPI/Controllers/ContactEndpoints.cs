using Application;
using Infrastrcuture;
using Microsoft.EntityFrameworkCore;
namespace EllamAPI;
public static class ContactEndpoints
{
    private sealed record Change(long Id, string FieldName, string? NewValue, string ActorId, DateTimeOffset RecordedAt);
    public static void MapContactEndpoints(this WebApplication app)
    {
        var contacts = app.MapGroup("/api/v1/contacts").RequireAuthorization();
        contacts.AddEndpointFilter(async (context, next) =>
        {
            try { return await next(context); }
            catch (ContactInUseException)
            {
                return Results.Conflict(new { error = "مخاطب به پرونده دیگری متصل است. حذف یا تغییر کسب‌وکار آن امکان‌پذیر نیست." });
            }
        });
        contacts.MapGet("/", async (ContactQueries queries, CancellationToken ct) => Results.Ok(await queries.List(ct)));
        contacts.MapGet("/{id:guid}/changes", async (Guid id, int page, EllamDbContext db, CancellationToken ct) =>
        {
            if (page is < 1 or > 1000000) return Results.BadRequest();
            var history = db.Database.SqlQuery<Change>($"SELECT Id, FieldName, NewValue, ActorId, RecordedAt FROM ContactChanges WHERE ContactId={id}");
            var rows = await history.OrderByDescending(x => x.Id).Skip((page-1)*20).Take(20).ToListAsync(ct);
            var ids = rows.Select(x => x.ActorId).Distinct().ToArray();
            var actors = await db.Users.Where(x => ids.Contains(x.Id)).ToDictionaryAsync(x => x.Id,x => x.UserName,ct);
            return Results.Ok(new { total = await history.CountAsync(ct), items = rows.Select(x => new {
                x.Id, x.FieldName, x.NewValue, x.RecordedAt, actor = actors.GetValueOrDefault(x.ActorId) ?? x.ActorId
            }) });
        }).RequireAuthorization(p => p.RequireRole(AppRoles.Owner, AppRoles.Admin, AppRoles.Sales, AppRoles.Auditor));
        contacts.MapGet("/{id:guid}", async (Guid id, ContactQueries queries, CancellationToken ct) => await queries.Find(id, ct) is { } item ? Results.Ok(item) : Results.NotFound());
        contacts.MapPost("/", async (ContactInput input, ContactCommands commands, CancellationToken ct) => ContactCommands.Validate(input) is { } error ? Results.BadRequest(new { error }) : await commands.Create(input, ct) is { } item ? Results.Ok(item) : Results.BadRequest(new { error = "کسب‌وکار پیدا نشد." })).RequireAuthorization(policy => policy.RequireRole(AppRoles.Owner, AppRoles.Admin, AppRoles.Sales));
        contacts.MapPut("/{id:guid}", async (Guid id, ContactInput input, ContactCommands commands, CancellationToken ct) => ContactCommands.Validate(input) is { } error ? Results.BadRequest(new { error }) : await commands.Update(id, input, ct) is { } item ? Results.Ok(item) : Results.NotFound()).RequireAuthorization(policy => policy.RequireRole(AppRoles.Owner, AppRoles.Admin, AppRoles.Sales));
        contacts.MapDelete("/{id:guid}", async (Guid id, ContactCommands commands, CancellationToken ct) => await commands.Delete(id, ct) ? Results.NoContent() : Results.NotFound()).RequireAuthorization(policy => policy.RequireRole(AppRoles.Owner, AppRoles.Admin));
    }
}
