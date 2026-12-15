using System.Text;
using Domain;
using Infrastrcuture;
using Microsoft.EntityFrameworkCore;

namespace EllamAPI.BackgroundJobs;

public static class OrganizationPhoneObservations
{
    public static string? Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var input = value.Trim();
        if (input.Length is < 7 or > 30) return null;
        var digits = new StringBuilder();
        for (var i = 0; i < input.Length; i++)
        {
            var c = input[i];
            if (c is >= '0' and <= '9') digits.Append(c);
            else if (c is >= '۰' and <= '۹') digits.Append((char)('0' + c - '۰'));
            else if (c is >= '٠' and <= '٩') digits.Append((char)('0' + c - '٠'));
            else if (c == '+' && i == 0) { }
            else if (c is ' ' or '(' or ')' or '-' or '.' or '\u200e' or '\u200f' or '\u061c' or '\u200c' or '\u00a0' or '\u202f') { }
            else return null;
        }
        return digits.Length is >= 7 and <= 15 ? (input[0] == '+' ? "+" : "") + digits : null;
    }

    // Caller must hold the same serializable transaction as the organization update.
    public static async Task Record(EllamDbContext db, Organization item, IEnumerable<string> observations, Guid sourceId, string sourceUrl, CancellationToken ct)
    {
        var numbers = observations.Take(100).Select(Normalize).Where(x => x is not null).Select(x => x!).Distinct(StringComparer.Ordinal).ToArray();
        if (numbers.Length == 0) return;
        var existing = await db.OrganizationPhones.Where(x => x.OrganizationId == item.Id && numbers.Contains(x.Number)).ToListAsync(ct);
        var now = DateTimeOffset.UtcNow;
        foreach (var number in numbers)
        {
            var entry = existing.SingleOrDefault(x => x.Number == number);
            if (entry is null) db.OrganizationPhones.Add(new OrganizationPhone { OrganizationId = item.Id, Number = number, SourceId = sourceId, SourceUrl = sourceUrl, FirstObservedAt = now, LastObservedAt = now });
            else { entry.LastObservedAt = now; entry.SourceId = sourceId; entry.SourceUrl = sourceUrl; }
        }
    }
}
