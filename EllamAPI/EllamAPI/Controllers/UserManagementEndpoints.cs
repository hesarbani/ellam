using System.Security.Claims;
using System.IdentityModel.Tokens.Jwt;
using Domain;
using Infrastrcuture;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace EllamAPI;

public sealed record ChangeUserRoleRequest(string Role);
public sealed record ChangeUserAvailabilityRequest(bool? Disabled);

public static class UserManagementEndpoints
{
    // Account changes and login share this transaction lock. It prevents a login
    // from creating a session behind a concurrent revocation.
    internal static async Task LockAccountsAsync(EllamDbContext db, CancellationToken ct) =>
        await db.Database.ExecuteSqlRawAsync("DECLARE @result int; EXEC @result = sp_getapplock @Resource = 'Ellam.Accounts', @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = 15000; IF @result < 0 THROW 51000, 'Could not acquire account lock.', 1;", ct);

    private static readonly DateTimeOffset DisabledUntil = new(9999, 12, 31, 23, 59, 59, TimeSpan.Zero);

    public static void MapUserManagementEndpoints(this WebApplication app)
    {
        app.MapGet("/api/v1/users/paged", async (int? page, int? pageSize, string? search, UserManager<IdentityUser> users, EllamDbContext db, CancellationToken ct) =>
        {
            var current = page ?? 1;
            var size = pageSize ?? 20;
            if (current is < 1 or > 1000000 || size is < 1 or > 100 || (search?.Length ?? 0) > 150)
                return Results.BadRequest(new { error = "پارامتر صفحه‌بندی یا جستجو معتبر نیست." });
            var term = (search ?? "").Trim().ToUpperInvariant();
            var query = users.Users.AsNoTracking().Where(u => u.NormalizedUserName != null && u.NormalizedUserName.Contains(term));
            var total = await query.CountAsync(ct);
            var items = await query.OrderBy(u => u.NormalizedUserName).ThenBy(u => u.Id).Skip((current - 1) * size).Take(size).ToListAsync(ct);
            var ids = items.Select(u=>u.Id).ToArray();
            var active = await db.AuthSessions.AsNoTracking().Where(x=>ids.Contains(x.UserId) && x.RevokedAt==null && x.ExpiresAt>DateTimeOffset.UtcNow)
                .GroupBy(x=>x.UserId).Select(g=>new { Id=g.Key, Count=g.Count() }).ToDictionaryAsync(x=>x.Id,x=>x.Count,ct);
            var result = new List<object>();
            foreach (var user in items) result.Add(new { user.Id, user.UserName, ActiveSessions=active.GetValueOrDefault(user.Id), Roles = await users.GetRolesAsync(user), Locked = await users.IsLockedOutAsync(user), Disabled = user.LockoutEnd == DisabledUntil });
            return Results.Ok(new { Items = result, Total = total, Page = current, PageSize = size });
        }).RequireAuthorization(policy => policy.RequireRole(AppRoles.Owner, AppRoles.Admin));

        app.MapPut("/api/v1/users/{id}/revoke-sessions", async (string id, HttpContext context, EllamDbContext db, CancellationToken ct) =>
        {
            var actor = context.User.FindFirstValue(ClaimTypes.NameIdentifier);
            if (string.IsNullOrEmpty(actor) || !Guid.TryParse(context.User.FindFirstValue(JwtRegisteredClaimNames.Jti),out var current))
                return Results.Unauthorized();
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            await LockAccountsAsync(db,ct);
            if (!await IsActiveOwnerSessionAsync(db, actor, context.User, ct)) return Results.Forbid();
            if (!await db.Users.AnyAsync(x=>x.Id==id,ct)) return Results.NotFound();
            var now = DateTimeOffset.UtcNow;
            var count = await db.AuthSessions.Where(x=>x.UserId==id && x.Id!=current && x.RevokedAt==null && x.ExpiresAt>now)
                .ExecuteUpdateAsync(setters=>setters.SetProperty(x=>x.RevokedAt,now),ct);
            if (count>0)
            {
                db.AccountAuditEvents.Add(new AccountAuditEvent { ActorId=actor, TargetUserId=id, Action="SessionsRevoked", Detail=count.ToString(System.Globalization.CultureInfo.InvariantCulture) });
                await db.SaveChangesAsync(ct);
            }
            await tx.CommitAsync(ct);
            return Results.Ok(new { revoked=count });
        }).RequireAuthorization(policy => policy.RequireRole(AppRoles.Owner));

        app.MapPut("/api/v1/users/{id}/role", async (string id, ChangeUserRoleRequest request, HttpContext context, UserManager<IdentityUser> users, EllamDbContext db, CancellationToken ct) =>
        {
            if (!AppRoles.All.Contains(request.Role)) return Results.BadRequest(new { error = "نقش انتخاب‌شده معتبر نیست." });
            var actor = context.User.FindFirstValue(ClaimTypes.NameIdentifier);
            if (string.IsNullOrEmpty(actor)) return Results.Unauthorized();
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            await LockAccountsAsync(db, ct);
            if (!await IsActiveOwnerSessionAsync(db, actor, context.User, ct)) return Results.Forbid();
            var target = await users.FindByIdAsync(id);
            if (target is null) return Results.NotFound();
            var current = await users.GetRolesAsync(target);
            if (actor == id && request.Role != AppRoles.Owner) return Results.Conflict(new { error = "مالک نمی‌تواند نقش خود را حذف کند." });
            if (current.Contains(AppRoles.Owner) && request.Role != AppRoles.Owner && !await OtherActiveOwnerExistsAsync(db, id, ct))
                return Results.Conflict(new { error = "آخرین مالک فعال قابل حذف نیست." });
            if (current.Count == 1 && current[0] == request.Role) return Results.NoContent();
            var removed = await users.RemoveFromRolesAsync(target, current);
            if (!removed.Succeeded) return Results.Conflict(new { error = "تغییر نقش انجام نشد." });
            var added = await users.AddToRoleAsync(target, request.Role);
            if (!added.Succeeded) return Results.Conflict(new { error = "تغییر نقش انجام نشد." });
            db.AccountAuditEvents.Add(new AccountAuditEvent { TargetUserId = id, ActorId = actor, Action = "RoleChanged", Detail = request.Role });
            await db.SaveChangesAsync(ct);
            await RevokeAsync(db, id, ct);
            await tx.CommitAsync(ct);
            return Results.NoContent();
        }).RequireAuthorization(policy => policy.RequireRole(AppRoles.Owner));

        app.MapPut("/api/v1/users/{id}/availability", async (string id, ChangeUserAvailabilityRequest request, HttpContext context, UserManager<IdentityUser> users, EllamDbContext db, CancellationToken ct) =>
        {
            if (request.Disabled is null) return Results.BadRequest(new { error = "وضعیت حساب مشخص نشده است." });
            var actor = context.User.FindFirstValue(ClaimTypes.NameIdentifier);
            if (string.IsNullOrEmpty(actor)) return Results.Unauthorized();
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            await LockAccountsAsync(db, ct);
            if (!await IsActiveOwnerSessionAsync(db, actor, context.User, ct)) return Results.Forbid();
            var target = await users.FindByIdAsync(id);
            if (target is null) return Results.NotFound();
            if (actor == id && request.Disabled.Value) return Results.Conflict(new { error = "مالک نمی‌تواند حساب خود را غیرفعال کند." });
            if (request.Disabled.Value && await users.IsInRoleAsync(target, AppRoles.Owner) && !await OtherActiveOwnerExistsAsync(db, id, ct))
                return Results.Conflict(new { error = "آخرین مالک فعال قابل غیرفعال‌سازی نیست." });
            target.LockoutEnabled = true;
            target.LockoutEnd = request.Disabled.Value ? DisabledUntil : null;
            target.AccessFailedCount = 0;
            var saved = await users.UpdateAsync(target);
            if (!saved.Succeeded) return Results.Conflict(new { error = "تغییر وضعیت حساب انجام نشد." });
            db.AccountAuditEvents.Add(new AccountAuditEvent { TargetUserId = id, ActorId = actor, Action = request.Disabled.Value ? "AccountDisabled" : "AccountEnabled" });
            await db.SaveChangesAsync(ct);
            await RevokeAsync(db, id, ct);
            await tx.CommitAsync(ct);
            return Results.NoContent();
        }).RequireAuthorization(policy => policy.RequireRole(AppRoles.Owner));
    }

    private static Task RevokeAsync(EllamDbContext db, string id, CancellationToken ct) =>
        db.AuthSessions.Where(x => x.UserId == id && x.RevokedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.RevokedAt, DateTimeOffset.UtcNow), ct);

    internal static Task<bool> IsActiveOwnerAsync(EllamDbContext db, string id, CancellationToken ct) =>
        (from user in db.Users.AsNoTracking()
         join membership in db.UserRoles on user.Id equals membership.UserId
         join role in db.Roles on membership.RoleId equals role.Id
         where user.Id == id && role.NormalizedName == "OWNER" && (user.LockoutEnd == null || user.LockoutEnd <= DateTimeOffset.UtcNow)
         select user.Id).AnyAsync(ct);

    // Authentication occurs before the account lock is taken. A session can
    // be revoked while this request waits, so check it again under that lock.
    internal static async Task<bool> IsActiveOwnerSessionAsync(EllamDbContext db, string id, ClaimsPrincipal principal, CancellationToken ct)
    {
        if (!Guid.TryParse(principal.FindFirstValue(JwtRegisteredClaimNames.Jti), out var sessionId)) return false;
        if (!await db.AuthSessions.AsNoTracking().AnyAsync(s => s.Id == sessionId && s.UserId == id && s.RevokedAt == null && s.ExpiresAt > DateTimeOffset.UtcNow, ct)) return false;
        return await IsActiveOwnerAsync(db, id, ct);
    }

    private static Task<bool> OtherActiveOwnerExistsAsync(EllamDbContext db, string id, CancellationToken ct) =>
        (from user in db.Users.AsNoTracking()
         join membership in db.UserRoles on user.Id equals membership.UserId
         join role in db.Roles on membership.RoleId equals role.Id
         where user.Id != id && role.NormalizedName == "OWNER" && (user.LockoutEnd == null || user.LockoutEnd < DisabledUntil)
         select user.Id).AnyAsync(ct);
}
