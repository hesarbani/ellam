using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Domain;
using Infrastrcuture;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
namespace EllamAPI;
public static class AuthEndpoints
{
    internal const int MaxUsernameLength = 256;
    internal const int MaxPasswordLength = 1024;

    // Caller holds the same transaction lock used for login and owner actions.
    // Previously issued sessions must not become usable when a temporary lock expires.
    private static async Task RecordFailure(UserManager<IdentityUser> users, IdentityUser user, EllamDbContext db, CancellationToken ct)
    {
        if (!(await users.AccessFailedAsync(user)).Succeeded || !await users.IsLockedOutAsync(user)) return;
        var now = DateTimeOffset.UtcNow;
        await db.AuthSessions.Where(s => s.UserId == user.Id && s.RevokedAt == null && s.ExpiresAt > now)
            .ExecuteUpdateAsync(setters => setters.SetProperty(s => s.RevokedAt, now), ct);
        db.AccountAuditEvents.Add(new AccountAuditEvent { ActorId = "system", TargetUserId = user.Id, Action = "AccountLocked" });
        await db.SaveChangesAsync(ct);
    }

    public static void MapAuthEndpoints(this WebApplication app, string issuer, string audience, string jwtKey)
    {
var sessionLifetimeDays = Math.Clamp(app.Configuration.GetValue("Authentication:SessionLifetimeDays", 7), 1, 30);
var auth = app.MapGroup("/api/v1/auth");
auth.MapPost("/login", async (LoginRequest request, UserManager<IdentityUser> users, EllamDbContext db, HttpContext context) => {
    if (string.IsNullOrWhiteSpace(request.Username) || request.Username.Length > MaxUsernameLength || string.IsNullOrEmpty(request.Password) || request.Password.Length > MaxPasswordLength) return Results.Unauthorized();
    if ((!app.Environment.IsDevelopment() || app.Configuration.GetValue<bool>("Authentication:SharedLoginLimit")) &&
        !await SharedLoginLimit.Admit(db,context,jwtKey))
    {
        context.Response.Headers.RetryAfter = "60";
        return Results.StatusCode(StatusCodes.Status429TooManyRequests);
    }
    await using var transaction = await db.Database.BeginTransactionAsync(context.RequestAborted);
    await UserManagementEndpoints.LockAccountsAsync(db, context.RequestAborted);
    var user = await users.FindByNameAsync(request.Username);
    if (user is null || await users.IsLockedOutAsync(user)) return Results.Unauthorized();
    if (!await users.CheckPasswordAsync(user, request.Password)) { await RecordFailure(users,user,db,context.RequestAborted); await transaction.CommitAsync(context.RequestAborted); return Results.Unauthorized(); }
    await users.ResetAccessFailedCountAsync(user); var roles = await users.GetRolesAsync(user);
    var sessionId = Guid.NewGuid(); var claims = new List<Claim> { new(JwtRegisteredClaimNames.Sub, user.Id), new(ClaimTypes.Name, user.UserName ?? ""), new(JwtRegisteredClaimNames.Jti, sessionId.ToString()) }; claims.AddRange(roles.Select(role => new Claim(ClaimTypes.Role, role)));
    var expiry = DateTime.UtcNow.AddDays(sessionLifetimeDays); db.AuthSessions.Add(new AuthSession { Id = sessionId, UserId = user.Id, ExpiresAt = expiry }); await db.SaveChangesAsync(); await transaction.CommitAsync(context.RequestAborted); var token = new JwtSecurityToken(issuer, audience, claims, expires: expiry, signingCredentials: new SigningCredentials(new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtKey)), SecurityAlgorithms.HmacSha256));
    context.Response.Cookies.Append("ellam_access", new JwtSecurityTokenHandler().WriteToken(token), new CookieOptions { HttpOnly = true, Secure = !app.Environment.IsDevelopment() || context.Request.IsHttps, SameSite = SameSiteMode.Strict, IsEssential = true, Expires = expiry, Path = "/" });
    return Results.Ok(new { username = user.UserName, roles, expiresAt = expiry });
}).RequireRateLimiting("login");
auth.MapGet("/me", (ClaimsPrincipal user) => Results.Ok(new { username = user.Identity?.Name, roles = user.FindAll(ClaimTypes.Role).Select(c => c.Value) })).RequireAuthorization();
auth.MapPost("/logout", async (HttpContext context, EllamDbContext db, CancellationToken ct) => {
    if (Guid.TryParse(context.User.FindFirstValue(JwtRegisteredClaimNames.Jti), out var id)) {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await UserManagementEndpoints.LockAccountsAsync(db, ct);
        var session = await db.AuthSessions.FindAsync([id], ct);
        if (session is not null && session.RevokedAt is null) { session.RevokedAt = DateTimeOffset.UtcNow; await db.SaveChangesAsync(ct); }
        await transaction.CommitAsync(ct);
    }
    context.Response.Cookies.Delete("ellam_access", new CookieOptions { Path = "/", Secure = !app.Environment.IsDevelopment() || context.Request.IsHttps, SameSite = SameSiteMode.Strict });
    return Results.NoContent();
});
auth.MapPost("/change-password", async (ChangePasswordRequest request, HttpContext context, UserManager<IdentityUser> users, EllamDbContext db, CancellationToken ct) => {
    var id = context.User.FindFirstValue(ClaimTypes.NameIdentifier);
    if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(request.CurrentPassword) || string.IsNullOrEmpty(request.NewPassword)) return Results.BadRequest(new { error = "اطلاعات گذرواژه کامل نیست." });
    if (!Guid.TryParse(context.User.FindFirstValue(JwtRegisteredClaimNames.Jti), out var sessionId)) return Results.Unauthorized();
    await using var transaction = await db.Database.BeginTransactionAsync(ct);
    await UserManagementEndpoints.LockAccountsAsync(db, ct);
    var user = await users.FindByIdAsync(id);
    // Authorization middleware runs before this transaction. Account disable,
    // logout, or another password change may revoke the session while this
    // request waits for the account lock, so check again while holding it.
    if (user is null || await users.IsLockedOutAsync(user) ||
        !await db.AuthSessions.AsNoTracking().AnyAsync(s => s.Id == sessionId && s.UserId == id && s.RevokedAt == null && s.ExpiresAt > DateTimeOffset.UtcNow, ct)) return Results.Unauthorized();
    if (request.CurrentPassword.Length > AuthEndpoints.MaxPasswordLength || request.NewPassword.Length > AuthEndpoints.MaxPasswordLength)
        return Results.BadRequest(new { error = "گذرواژه نمی‌تواند بیش از ۱۰۲۴ نویسه باشد." });
    if (!await users.CheckPasswordAsync(user, request.CurrentPassword))
    {
        await RecordFailure(users,user,db,ct);
        await transaction.CommitAsync(ct);
        return Results.BadRequest(new { error = "گذرواژه فعلی یا گذرواژه جدید معتبر نیست." });
    }
    var changed = await users.ChangePasswordAsync(user, request.CurrentPassword, request.NewPassword);
    if (!changed.Succeeded) { await transaction.RollbackAsync(ct); return Results.BadRequest(new { error = "گذرواژه فعلی یا گذرواژه جدید معتبر نیست." }); }
    db.AccountAuditEvents.Add(new AccountAuditEvent { TargetUserId = id, ActorId = id, Action = "PasswordChanged" });
    await db.SaveChangesAsync(ct);
    await db.AuthSessions.Where(s => s.UserId == id && s.RevokedAt == null).ExecuteUpdateAsync(setters => setters.SetProperty(s => s.RevokedAt, DateTimeOffset.UtcNow), ct);
    await transaction.CommitAsync(ct);
    context.Response.Cookies.Delete("ellam_access", new CookieOptions { Path = "/", Secure = !app.Environment.IsDevelopment() || context.Request.IsHttps, SameSite = SameSiteMode.Strict });
    return Results.NoContent();
}).RequireAuthorization().RequireRateLimiting("login");
app.MapGet("/api/v1/roles", () => Results.Ok(AppRoles.All)).RequireAuthorization(policy => policy.RequireRole(AppRoles.Owner, AppRoles.Admin));
app.MapGet("/api/v1/users", async (UserManager<IdentityUser> users, CancellationToken ct) => { var list = await users.Users.AsNoTracking().OrderBy(u => u.UserName).Take(100).ToListAsync(ct); var result = new List<object>(); foreach (var user in list) result.Add(new { user.Id, user.UserName, Roles = await users.GetRolesAsync(user), Locked = await users.IsLockedOutAsync(user) }); return Results.Ok(result); }).RequireAuthorization(policy => policy.RequireRole(AppRoles.Owner, AppRoles.Admin));
app.MapPost("/api/v1/users", async (CreateUserRequest request, HttpContext context, UserManager<IdentityUser> users, EllamDbContext db, CancellationToken ct) => {
    if (!AppRoles.All.Contains(request.Role) || string.IsNullOrWhiteSpace(request.Username) || request.Username.Length > AuthEndpoints.MaxUsernameLength || string.IsNullOrEmpty(request.Password) || request.Password.Length > AuthEndpoints.MaxPasswordLength) return Results.BadRequest(new { error = "اطلاعات حساب یا نقش معتبر نیست." });
    var actor = context.User.FindFirstValue(ClaimTypes.NameIdentifier);
    if (string.IsNullOrEmpty(actor)) return Results.Unauthorized();
    await using var transaction = await db.Database.BeginTransactionAsync(ct);
    await UserManagementEndpoints.LockAccountsAsync(db, ct);
    if (!await UserManagementEndpoints.IsActiveOwnerSessionAsync(db, actor, context.User, ct)) return Results.Forbid();
    var user = new IdentityUser { UserName = request.Username, LockoutEnabled = true };
    var result = await users.CreateAsync(user, request.Password);
    if (!result.Succeeded) return Results.BadRequest(new { errors = result.Errors.Select(e => e.Description) });
    var role = await users.AddToRoleAsync(user, request.Role);
    if (!role.Succeeded) return Results.BadRequest(new { errors = role.Errors.Select(e => e.Description) });
    db.AccountAuditEvents.Add(new AccountAuditEvent { TargetUserId = user.Id, ActorId = actor, Action = "AccountCreated", Detail = request.Role });
    await db.SaveChangesAsync(ct);
    await transaction.CommitAsync(ct);
    return Results.Created($"/api/v1/users/{user.Id}", new { user.Id, user.UserName, request.Role });
}).RequireAuthorization(policy => policy.RequireRole(AppRoles.Owner));

    }
}

