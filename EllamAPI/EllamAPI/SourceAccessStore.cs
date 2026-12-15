using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Data;
using Domain;
using Infrastrcuture;
using Microsoft.EntityFrameworkCore;

namespace EllamAPI;

public sealed record SourceAccessInput(string Mode, string? Token, bool ClearToken = false)
{
    public override string ToString() => $"SourceAccessInput {{ Mode = {Mode}, Token = [redacted], ClearToken = {ClearToken} }}";
}
public sealed record SourceAccessView(string Mode, bool HasToken, bool Operational);
// Internal only: never serialize or log this value.
public sealed record SourceAccessCredential(string Mode, string? Token, int Revision = 0)
{
    public override string ToString() => $"SourceAccessCredential {{ Mode = {Mode}, Token = [redacted] }}";
}

public sealed class SourceAccessStore(EllamDbContext db)
{
    private static byte[] Entropy(Guid sourceId) => Encoding.UTF8.GetBytes("Ellam.SourceAccess.v1:" + sourceId.ToString("N"));
    private static string Authority(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps || !string.IsNullOrEmpty(uri.UserInfo))
            throw new InvalidOperationException("نشانی منبع معتبر نیست.");
        return uri.GetLeftPart(UriPartial.Authority).ToLowerInvariant();
    }

    public async Task<SourceAccessView?> GetViewAsync(Guid sourceId, CancellationToken ct)
    {
        var source = await db.DiscoverySources.AsNoTracking().SingleOrDefaultAsync(x => x.Id == sourceId, ct);
        if (source is null) return null;
        var setting = await db.SourceAccessSettings.AsNoTracking().SingleOrDefaultAsync(x => x.SourceId == sourceId, ct);
        return View(setting, source.BaseUrl);
    }

    public async Task<SourceAccessView?> SaveAsync(Guid sourceId, SourceAccessInput input, CancellationToken ct)
    {
        if (input.Mode is not ("Public" or "BearerToken" or "BrowserSession")) throw new ArgumentException("نوع اتصال معتبر نیست.");
        if (!string.IsNullOrEmpty(input.Token) && (input.Token.Length is < 16 or > 4096 ||
            !Regex.IsMatch(input.Token, @"\A[A-Za-z0-9\-._~+/]+=*\z", RegexOptions.CultureInvariant)))
            throw new ArgumentException("توکن معتبر نیست؛ توکن Bearer باید ۱۶ تا ۴۰۹۶ نویسه مجاز داشته باشد.");
        if (input.ClearToken && !string.IsNullOrEmpty(input.Token)) throw new ArgumentException("ثبت و حذف توکن هم‌زمان مجاز نیست.");
        if (input.Mode != "BearerToken" && !string.IsNullOrEmpty(input.Token)) throw new ArgumentException("توکن فقط در حالت Bearer قابل ثبت است.");
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var source = await db.DiscoverySources.FromSqlInterpolated($"SELECT * FROM [DiscoverySources] WITH (UPDLOCK,HOLDLOCK) WHERE [Id]={sourceId}").SingleOrDefaultAsync(ct);
        if (source is null) return null;
        var authority = Authority(source.BaseUrl);
        var setting = await db.SourceAccessSettings.SingleOrDefaultAsync(x => x.SourceId == sourceId, ct);
        if (setting is null) { setting = new SourceAccessSetting { SourceId = sourceId }; db.SourceAccessSettings.Add(setting); }
        else setting.Revision = checked(setting.Revision + 1);
        if (input.Mode != "BearerToken" || input.ClearToken) { setting.TokenCiphertext = null; setting.TokenAuthority = null; }
        if (!string.IsNullOrEmpty(input.Token))
        {
            if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
            var bytes = Encoding.UTF8.GetBytes(input.Token);
            try { setting.TokenCiphertext = ProtectedData.Protect(bytes, Entropy(sourceId), DataProtectionScope.CurrentUser); }
            finally { CryptographicOperations.ZeroMemory(bytes); }
            setting.TokenAuthority = authority;
        }
        if (input.Mode == "BearerToken" && setting.TokenCiphertext is not null && setting.TokenAuthority != authority)
            throw new ArgumentException("میزبان منبع تغییر کرده است؛ توکن جدید ثبت یا توکن قبلی حذف شود.");
        setting.Mode = input.Mode;
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return View(setting, source.BaseUrl);
    }

    public async Task<SourceAccessCredential?> GetCredentialAsync(Guid sourceId, CancellationToken ct)
    {
        var source = await db.DiscoverySources.AsNoTracking().SingleOrDefaultAsync(x => x.Id == sourceId, ct);
        if (source is null) return null;
        var setting = await db.SourceAccessSettings.AsNoTracking().SingleOrDefaultAsync(x => x.SourceId == sourceId, ct);
        if (setting is null || setting.Mode == "Public") return new SourceAccessCredential("Public", null, setting?.Revision ?? 0);
        if (setting.Mode != "BearerToken" || setting.TokenCiphertext is null || setting.TokenAuthority != Authority(source.BaseUrl))
            throw new InvalidOperationException("دسترسی امن این منبع تنظیم یا تأیید نشده است.");
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        var bytes = ProtectedData.Unprotect(setting.TokenCiphertext, Entropy(sourceId), DataProtectionScope.CurrentUser);
        try { return new SourceAccessCredential(setting.Mode, Encoding.UTF8.GetString(bytes), setting.Revision); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    private static SourceAccessView View(SourceAccessSetting? setting, string url) => new(
        setting?.Mode ?? "Public", setting?.TokenCiphertext is not null && setting.TokenAuthority == Authority(url),
        (setting?.Mode ?? "Public") == "Public" || (setting?.Mode == "BearerToken" && setting.TokenCiphertext is not null && setting.TokenAuthority == Authority(url)));
}
