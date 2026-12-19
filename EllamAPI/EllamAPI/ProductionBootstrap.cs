using Infrastrcuture;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace EllamAPI;

// Explicit one-time operator command. Migration deployment is a separate operation.
internal static class ProductionBootstrap
{
    internal static async Task InitializeAsync(IServiceProvider services, IConfiguration configuration)
    {
        if (configuration.GetValue<bool>("Bootstrap:AllowWeakPassword"))
            throw new InvalidOperationException("Weak bootstrap passwords are not permitted in production.");
        var username = configuration["Bootstrap:Username"];
        var password = configuration["Bootstrap:Password"];
        if (string.IsNullOrWhiteSpace(username) || string.IsNullOrEmpty(password) ||
            username.Length > AuthEndpoints.MaxUsernameLength || password.Length > AuthEndpoints.MaxPasswordLength)
            throw new InvalidOperationException("Bootstrap username and password are required from protected configuration.");

        var db = services.GetRequiredService<EllamDbContext>();
        if ((await db.Database.GetPendingMigrationsAsync()).Any())
            throw new InvalidOperationException("Apply reviewed database migrations before production initialization.");
        var roles = services.GetRequiredService<RoleManager<IdentityRole>>();
        var users = services.GetRequiredService<UserManager<IdentityUser>>();
        await using var transaction = await db.Database.BeginTransactionAsync();
        await UserManagementEndpoints.LockAccountsAsync(db, CancellationToken.None);
        if (await users.Users.AnyAsync())
            throw new InvalidOperationException("Database already contains users; bootstrap will not modify accounts or roles.");

        foreach (var name in AppRoles.All)
        {
            if (await roles.RoleExistsAsync(name)) continue;
            var createdRole = await roles.CreateAsync(new IdentityRole(name));
            if (!createdRole.Succeeded) throw new InvalidOperationException("Unable to create bootstrap roles.");
        }
        var owner = new IdentityUser { UserName = username, LockoutEnabled = true };
        var created = await users.CreateAsync(owner, password);
        if (!created.Succeeded) throw new InvalidOperationException("Bootstrap account did not pass identity validation.");
        var assigned = await users.AddToRoleAsync(owner, AppRoles.Owner);
        if (!assigned.Succeeded) throw new InvalidOperationException("Unable to assign bootstrap owner role.");
        await transaction.CommitAsync();
        Console.WriteLine("Initial owner created. Remove bootstrap credentials from configuration.");
    }
}
