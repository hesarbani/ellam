using System.Text.Json;
using System.Text.RegularExpressions;

namespace Application;

// Parses only the bounded process output, never raw page HTML or cookies.
// "visible_only" explicitly means an observation, not an exhausted frontier.
public sealed record DivarListingObservation(string[] Advertisements, string[] Listings, bool MayBeTruncated);
public static partial class DivarListingOutput
{
    [GeneratedRegex("^/v/[^/]+/[A-Za-z0-9_-]{1,80}$", RegexOptions.CultureInvariant)]
    private static partial Regex AdPath();
    [GeneratedRegex("^/s/[^/]+(?:/[^/]+)*$", RegexOptions.CultureInvariant)]
    private static partial Regex ListingPath();

    public static bool TryParse(string output, out DivarListingObservation? observation, out string? failure)
    {
        observation = null; failure = "LISTING_RESPONSE_INVALID";
        if (output is null || output.Length > 512 * 1024) return false;
        try
        {
            using var json = JsonDocument.Parse(output, new JsonDocumentOptions { MaxDepth = 8 });
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("status", out var status) || status.ValueKind != JsonValueKind.String) return false;
            if (status.GetString() == "failed")
            {
                if (!root.TryGetProperty("error_code", out var error) || error.ValueKind != JsonValueKind.String) return false;
                var code = error.GetString();
                if (code is not ("URL_NOT_ALLOWED" or "INVALID_SOURCE_ID" or "SESSION_PROFILE_NOT_FOUND" or "PROFILE_IN_USE" or
                    "PLAYWRIGHT_NOT_INSTALLED" or "PROFILE_SECURITY_FAILED" or "LISTING_ACCESS_CHALLENGE" or "LISTING_NO_VISIBLE_LINKS" or
                    "LISTING_NO_SUPPORTED_LINKS" or "LISTING_AUTH_REQUIRED" or "LISTING_ACCESS_DENIED" or "LISTING_RATE_LIMITED" or
                    "LISTING_HTTP_ERROR" or "LISTING_REQUEST_BUDGET_EXHAUSTED" or "LISTING_SHARED_BUDGET_EXHAUSTED" or
                    "LISTING_BUDGET_STORAGE_FAILED" or "LISTING_BUDGET_CLOCK_ROLLBACK" or "NAVIGATION_CHANGED" or "LISTING_BROWSER_FAILED" or
                    "LISTING_NAVIGATION_FAILED" or "CONTINUOUS_NAVIGATION_FAILED" or "CONTINUOUS_PROCESS_FAILED")) return false;
                failure = code; return false;
            }
            if (status.GetString() != "completed" || !root.TryGetProperty("coverage", out var coverage) || coverage.GetString() != "visible_only" ||
                !root.TryGetProperty("may_be_truncated", out var truncated) || truncated.ValueKind is not (JsonValueKind.True or JsonValueKind.False) ||
                !root.TryGetProperty("links", out var links) || links.ValueKind != JsonValueKind.Object ||
                !links.TryGetProperty("advertisements", out var ads) || !links.TryGetProperty("listings", out var listings) ||
                ads.ValueKind != JsonValueKind.Array || listings.ValueKind != JsonValueKind.Array || ads.GetArrayLength() + listings.GetArrayLength() is < 1 or > 200)
                return false;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            if (!ReadUrls(ads, true, seen, out var adUrls) || !ReadUrls(listings, false, seen, out var listingUrls)) return false;
            observation = new(adUrls, listingUrls, truncated.GetBoolean()); failure = null; return true;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException) { return false; }
    }

    private static bool ReadUrls(JsonElement array, bool ad, HashSet<string> seen, out string[] urls)
    {
        var result = new List<string>(); urls = [];
        foreach (var item in array.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String || item.GetString() is not { Length: > 0 and <= 1000 } value ||
                !Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
                uri.IdnHost != "divar.ir" || !uri.IsDefaultPort || uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0 ||
                uri.AbsolutePath.Contains("%2f", StringComparison.OrdinalIgnoreCase) || uri.AbsolutePath.Contains("%5c", StringComparison.OrdinalIgnoreCase) ||
                uri.AbsolutePath.Contains("%25", StringComparison.OrdinalIgnoreCase) || uri.AbsolutePath.Contains("%2e", StringComparison.OrdinalIgnoreCase) ||
                !(ad ? AdPath() : ListingPath()).IsMatch(uri.AbsolutePath)) return false;
            var identity = ad ? "ad:" + uri.AbsolutePath.Split('/')[^1] : value;
            if (!seen.Add(identity)) return false;
            result.Add(value);
        }
        urls = result.ToArray(); return true;
    }
}
