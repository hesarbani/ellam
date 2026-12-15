using Infrastrcuture;
using Microsoft.EntityFrameworkCore;

namespace EllamAPI;

internal static class SourceAccessGuard
{
    internal static async Task<bool> IsPublic(EllamDbContext db, Guid sourceId, CancellationToken ct) =>
        !await db.SourceAccessSettings.AsNoTracking().AnyAsync(x => x.SourceId == sourceId && x.Mode != "Public", ct);

    internal static IResult NotReady() => Results.Conflict(new { error = "دریافت این منبع با روش دسترسی انتخاب‌شده هنوز فعال نیست.", code = "SOURCE_ACCESS_NOT_READY" });
}
