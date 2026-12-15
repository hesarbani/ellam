using Application;
namespace EllamAPI;
public static class ContactEndpoints
{
    public static void MapContactEndpoints(this WebApplication app)
    {
        var contacts = app.MapGroup("/api/v1/contacts").RequireAuthorization();
        contacts.MapGet("/", async (ContactQueries queries, CancellationToken ct) => Results.Ok(await queries.List(ct)));
        contacts.MapGet("/{id:guid}", async (Guid id, ContactQueries queries, CancellationToken ct) => await queries.Find(id, ct) is { } item ? Results.Ok(item) : Results.NotFound());
        contacts.MapPost("/", async (ContactInput input, ContactCommands commands, CancellationToken ct) => ContactCommands.Validate(input) is { } error ? Results.BadRequest(new { error }) : await commands.Create(input, ct) is { } item ? Results.Ok(item) : Results.BadRequest(new { error = "کسب‌وکار پیدا نشد." })).RequireAuthorization(policy => policy.RequireRole(AppRoles.Owner, AppRoles.Admin, AppRoles.Sales));
        contacts.MapPut("/{id:guid}", async (Guid id, ContactInput input, ContactCommands commands, CancellationToken ct) => ContactCommands.Validate(input) is { } error ? Results.BadRequest(new { error }) : await commands.Update(id, input, ct) is { } item ? Results.Ok(item) : Results.NotFound()).RequireAuthorization(policy => policy.RequireRole(AppRoles.Owner, AppRoles.Admin, AppRoles.Sales));
        contacts.MapDelete("/{id:guid}", async (Guid id, ContactCommands commands, CancellationToken ct) => await commands.Delete(id, ct) ? Results.NoContent() : Results.NotFound()).RequireAuthorization(policy => policy.RequireRole(AppRoles.Owner, AppRoles.Admin));
    }
}
