using Domain;
using EllamAPI.BackgroundJobs;
using Infrastrcuture;
using Microsoft.EntityFrameworkCore;

namespace EllamAPI;

public static class WorkspaceViews
{
    public static void MapWorkspaceViews(this WebApplication app)
    {
        var admin = app.MapGroup("/api/v1/workspace-views")
            .RequireAuthorization(p => p.RequireRole(AppRoles.Owner, AppRoles.Admin));
        admin.MapGet("/organizations/{id:guid}/channels", async (Guid id, string purpose, int page,
            EllamDbContext db, Application.IContactConsentEvaluator evaluator, CancellationToken ct) =>
        {
            if (!Valid(page, purpose) || string.IsNullOrWhiteSpace(purpose)) return Results.BadRequest();
            var contacts = db.Contacts.AsNoTracking().Where(c => c.OrganizationId == id);
            var items = new List<object>();
            foreach (var contact in await contacts.OrderBy(c => c.Name).ThenBy(c => c.Id).Skip((page-1)*20).Take(20).ToListAsync(ct))
            {
                var sms = await evaluator.Evaluate(contact.Id, PermissionChannel.Sms, purpose.Trim(), ct);
                var email = await evaluator.Evaluate(contact.Id, PermissionChannel.Email, purpose.Trim(), ct);
                items.Add(new { contact.Id, contact.Name, sms, email, hasPhone = contact.BusinessPhone.Length > 0 });
            }
            return Results.Ok(new { items, total = await contacts.CountAsync(ct) });
        });
        app.MapGet("/api/v1/workspace-views/agents", async (IEnumerable<JobHandlerRegistration> handlers, EllamDbContext db, CancellationToken ct) =>
        {
            var counts = await db.QueuedJobs.GroupBy(x => new { x.Kind, x.Status })
                .Select(g => new { g.Key.Kind, g.Key.Status, count = g.Count() }).ToListAsync(ct);
            return Results.Ok(handlers.OrderBy(x => x.Kind).Select(h => new {
                h.Kind, h.MaxAttempts, h.LeaseSeconds, h.Concurrency, h.ExpiredLeaseIsSafeToRetry,
                jobs = counts.Where(x => x.Kind == h.Kind).ToDictionary(x => x.Status.ToString(), x => x.count)
            }));
        }).RequireAuthorization(p => p.RequireRole(AppRoles.Owner, AppRoles.Admin, AppRoles.Technical));
    }

    static bool Valid(int page, string? search) => page is >= 1 and <= 1000000 && (search?.Length ?? 0) <= 100;
}
