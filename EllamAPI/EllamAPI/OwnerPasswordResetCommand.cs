using Domain;
using Infrastrcuture;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace EllamAPI;

/// <summary>Interactive, one-shot recovery for an owner account when no owner session is available.</summary>
public static class OwnerPasswordResetCommand
{
    public static async Task RunAsync(IServiceProvider services)
    {
        if (!Environment.UserInteractive || Console.IsInputRedirected || Console.IsOutputRedirected)
            throw new InvalidOperationException("Owner password reset requires an interactive terminal.");

        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<EllamDbContext>();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();

        await using var tx = await db.Database.BeginTransactionAsync();
        await UserManagementEndpoints.LockAccountsAsync(db, CancellationToken.None);
        var owners = await users.GetUsersInRoleAsync(AppRoles.Owner);
        if (owners.Count == 0) throw new InvalidOperationException("No owner account exists; no account was changed.");

        Console.WriteLine("Owner accounts:");
        for (var i = 0; i < owners.Count; i++) Console.WriteLine($"{i + 1}. {owners[i].UserName}");
        var selected = owners.Count == 1 ? 0 : ReadOwnerSelection(owners.Count);
        var owner = owners[selected];

        Console.Write("New password (input hidden): ");
        var password = ReadHiddenLine();
        Console.Write("Confirm new password: ");
        var confirmation = ReadHiddenLine();
        if (!string.Equals(password, confirmation, StringComparison.Ordinal))
            throw new InvalidOperationException("Passwords did not match; no account was changed.");
        if (password.Length < 12)
            throw new InvalidOperationException("Password must be at least 12 characters; no account was changed.");

        var validationErrors = new List<IdentityError>();
        foreach (var validator in users.PasswordValidators)
        {
            var result = await validator.ValidateAsync(users, owner, password);
            if (!result.Succeeded) validationErrors.AddRange(result.Errors);
        }
        if (validationErrors.Count > 0)
            throw new InvalidOperationException("Password does not meet the configured identity policy: " + string.Join("; ", validationErrors.Select(e => e.Description)));

        owner.PasswordHash = users.PasswordHasher.HashPassword(owner, password);
        owner.AccessFailedCount = 0;
        if (owner.LockoutEnd is { } lockoutEnd && lockoutEnd < DateTimeOffset.UtcNow.AddYears(100)) owner.LockoutEnd = null;
        var updated = await users.UpdateAsync(owner);
        if (!updated.Succeeded) throw new InvalidOperationException("Password reset failed: " + string.Join("; ", updated.Errors.Select(e => e.Description)));
        var stamp = await users.UpdateSecurityStampAsync(owner);
        if (!stamp.Succeeded) throw new InvalidOperationException("Could not invalidate existing sign-in tokens.");

        await db.AuthSessions.Where(s => s.UserId == owner.Id && s.RevokedAt == null)
            .ExecuteUpdateAsync(setters => setters.SetProperty(s => s.RevokedAt, DateTimeOffset.UtcNow));
        db.AccountAuditEvents.Add(new AccountAuditEvent
        {
            TargetUserId = owner.Id,
            ActorId = owner.Id,
            Action = "OwnerPasswordReset",
            Detail = "Interactive recovery command"
        });
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        Console.WriteLine($"Password reset completed for {owner.UserName}. Existing sessions were revoked.");
    }

    private static int ReadOwnerSelection(int count)
    {
        while (true)
        {
            Console.Write($"Select owner account (1-{count}): ");
            if (int.TryParse(Console.ReadLine(), out var selection) && selection >= 1 && selection <= count)
                return selection - 1;
            Console.WriteLine("Invalid selection.");
        }
    }

    private static string ReadHiddenLine()
    {
        var chars = new List<char>();
        while (true)
        {
            var key = Console.ReadKey(intercept: true);
            if (key.Key == ConsoleKey.Enter)
            {
                Console.WriteLine();
                return new string(chars.ToArray());
            }
            if (key.Key == ConsoleKey.Backspace)
            {
                if (chars.Count > 0) chars.RemoveAt(chars.Count - 1);
                continue;
            }
            if (!char.IsControl(key.KeyChar)) chars.Add(key.KeyChar);
        }
    }
}
