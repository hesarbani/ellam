using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Domain;

namespace Application;

// Stable scope identity and deterministic routing for independently approved profiles.
public static class WebsiteProfileScope
{
    public static string Kind(string rulesJson)
    {
        if (!WebsiteProfileRules.IsValid(rulesJson)) throw new ArgumentException("Invalid profile rules", nameof(rulesJson));
        using var rules = JsonDocument.Parse(rulesJson);
        return ProfileType(rules.RootElement);
    }
    public static string Key(string rulesJson)
    {
        if (!WebsiteProfileRules.IsValid(rulesJson)) throw new ArgumentException("Invalid profile rules", nameof(rulesJson));
        using var rules = JsonDocument.Parse(rulesJson);
        var scopes = rules.RootElement.GetProperty("pageTypes").EnumerateArray()
            .Select(x => x.GetProperty("urlPrefix").GetString()!.TrimEnd('/'))
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        // Preserve the historical key for existing business-detail profiles.
        // Directory profiles are disambiguated by page type, even for the same
        // prefix; no existing stored key is rewritten during selection.
        var type = ProfileType(rules.RootElement);
        var identity = type is "Listing" or "Category" ? JsonSerializer.Serialize(new { type, scopes }) : JsonSerializer.Serialize(scopes);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
    }

    public static WebsiteProfileVersion? Select(IEnumerable<WebsiteProfileVersion> profiles, DiscoverySource source, string url, string? pageType = null)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return null;
        var matches = new List<(WebsiteProfileVersion Profile, int Length, string Type)>();
        foreach (var profile in profiles)
        {
            if (!WebsiteProfileExecutor.Execute(profile, source, url, []).Applicable) continue;
            using var rules = JsonDocument.Parse(profile.RulesJson);
            // A known page type must never receive rules for another type.
            // Unknown pages use the historical unique-match-only fallback.
            var profileType = ProfileType(rules.RootElement);
            if (profileType == "Mixed" || pageType is "BusinessDetail" or "Listing" or "Category" && profileType != pageType) continue;
            var lengths = rules.RootElement.GetProperty("pageTypes").EnumerateArray().Select(x => x.GetProperty("urlPrefix").GetString()!.TrimEnd('/'))
                .Where(prefix => prefix.Length == 0 || uri.AbsolutePath == prefix || uri.AbsolutePath.StartsWith(prefix + "/", StringComparison.Ordinal))
                .Select(prefix => prefix.Length).ToArray();
            if (lengths.Length != 0) matches.Add((profile, lengths.Max(), profileType));
        }
        if (matches.Count == 0) return null;
        if (pageType is not ("BusinessDetail" or "Listing" or "Category") && matches.Select(x => x.Type).Distinct(StringComparer.Ordinal).Skip(1).Any()) return null;
        // A directory rule may only run once a current observation has
        // identified the page type; a unique URL prefix alone is not evidence.
        if (pageType is not ("BusinessDetail" or "Listing" or "Category") && matches.Any(x => x.Type is "Listing" or "Category")) return null;
        var max = matches.Max(x => x.Length);
        var best = matches.Where(x => x.Length == max).Take(2).ToArray();
        return best.Length == 1 ? best[0].Profile : null;
    }

    private static string ProfileType(JsonElement rules)
    {
        var names = rules.GetProperty("pageTypes").EnumerateArray().Select(x => x.GetProperty("name").GetString()!).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (names.Length == 1 && string.Equals(names[0], "Listing", StringComparison.OrdinalIgnoreCase)) return "Listing";
        if (names.Length == 1 && string.Equals(names[0], "Category", StringComparison.OrdinalIgnoreCase)) return "Category";
        if (names.Any(x => string.Equals(x, "Listing", StringComparison.OrdinalIgnoreCase) || string.Equals(x, "Category", StringComparison.OrdinalIgnoreCase))) return "Mixed";
        return "BusinessDetail";
    }
}
