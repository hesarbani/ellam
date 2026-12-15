using System.Text.Json;
using System.Text.RegularExpressions;
using Domain;

namespace Application;

public sealed record ProfileFieldValue(string Name, string Value, string Method, string Selector);
public sealed record ProfileExecutionResult(bool Applicable, IReadOnlyList<string> PageTypes,
    IReadOnlyList<ProfileFieldValue> Values, IReadOnlyList<string> UnsupportedFields);

// Operates only on already-fetched JSON documents. It never fetches URLs or executes code.
public static class WebsiteProfileExecutor
{
    private static readonly Regex Path = new(@"^\$(?:\.[A-Za-z_@][A-Za-z0-9_@-]*|\[[0-9]{1,4}\]){1,20}$", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50));

    public static ProfileExecutionResult Execute(WebsiteProfileVersion profile, DiscoverySource source, string pageUrl, IReadOnlyList<string> jsonDocuments)
    {
        var empty = new ProfileExecutionResult(false, [], [], []);
        if (!profile.IsActive || profile.ApprovedAt is null || string.IsNullOrWhiteSpace(profile.ApprovedBy) ||
            profile.SourceId != source.Id || profile.SourceRevision != source.Revision || source.Status != SourceReviewStatus.Approved ||
            !WebsiteProfileRules.IsValid(profile.RulesJson) ||
            !SafeUrl(source.BaseUrl, out var origin) || !SafeUrl(pageUrl, out var page) ||
            !string.Equals(origin.IdnHost, page.IdnHost, StringComparison.OrdinalIgnoreCase) ||
            !WithinPath(origin.AbsolutePath, page.AbsolutePath)) return empty;

        using var rules = JsonDocument.Parse(profile.RulesJson);
        var pageTypes = rules.RootElement.GetProperty("pageTypes").EnumerateArray()
            .Where(x => WithinPath(x.GetProperty("urlPrefix").GetString()!, page.AbsolutePath))
            .Select(x => x.GetProperty("name").GetString()!).ToArray();
        if (pageTypes.Length == 0) return empty;

        var values = new List<ProfileFieldValue>();
        var unsupported = new List<string>();
        foreach (var field in rules.RootElement.GetProperty("fields").EnumerateArray())
        {
            var name = field.GetProperty("name").GetString()!;
            var method = field.GetProperty("method").GetString()!;
            var selector = field.GetProperty("selector").GetString()!;
            if ((method != "jsonld" && method != "jsonpath") || !Path.IsMatch(selector)) { unsupported.Add(name); continue; }
            foreach (var json in jsonDocuments.Take(20))
            {
                if (json.Length > 262144) continue;
                try
                {
                    using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 32 });
                    if (method == "jsonld" && !IsBusinessDocument(document.RootElement)) continue;
                    // A phone selector pointing at the first element of a JSON
                    // array identifies the phone array, not only one number.
                    if (name == "phone" && selector.EndsWith("[0]", StringComparison.Ordinal) &&
                        TryResolve(document.RootElement, selector[..^3], out var phoneArray) && phoneArray.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var phone in phoneArray.EnumerateArray().Take(20))
                            if (phone.ValueKind == JsonValueKind.String && phone.GetString() is { Length: > 0 and <= 4000 } text)
                                values.Add(new(name, text, method, selector));
                        continue;
                    }
                    if (!TryResolve(document.RootElement, selector, out var result)) continue;
                    var value = result.ValueKind switch { JsonValueKind.String => result.GetString(), JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => result.GetRawText(), _ => null };
                    if (!string.IsNullOrWhiteSpace(value) && value.Length <= 4000) values.Add(new(name, value, method, selector));
                }
                catch (JsonException) { /* A bad embedded document must not stop other documents. */ }
            }
        }
        return new(true, pageTypes, values, unsupported);
    }

    // A site-wide root prefix cannot by itself establish that a page is a
    // business detail: it also matches directories, search, and the home page.
    public static bool HasSpecificPageScope(WebsiteProfileVersion profile, string pageUrl)
    {
        if (!WebsiteProfileRules.IsValid(profile.RulesJson) || !SafeUrl(pageUrl, out var page)) return false;
        using var rules = JsonDocument.Parse(profile.RulesJson);
        return rules.RootElement.GetProperty("pageTypes").EnumerateArray().Any(item =>
        {
            var prefix = item.GetProperty("urlPrefix").GetString()!;
            return prefix.TrimEnd('/').Length > 0 && WithinPath(prefix, page.AbsolutePath);
        });
    }

    private static bool SafeUrl(string value, out Uri uri)
    {
        uri = null!;
        return value is { Length: > 0 and <= 1000 } && !value.Contains('\\') &&
            !value.Contains("%2f", StringComparison.OrdinalIgnoreCase) && !value.Contains("%5c", StringComparison.OrdinalIgnoreCase) &&
            !value.Contains("%25", StringComparison.OrdinalIgnoreCase) && !value.Contains("%2e", StringComparison.OrdinalIgnoreCase) &&
            Uri.TryCreate(value, UriKind.Absolute, out uri!) && uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && string.IsNullOrEmpty(uri.UserInfo);
    }

    private static bool WithinPath(string prefix, string path)
    {
        var root = prefix.TrimEnd('/');
        return root.Length == 0 || path == root || path.StartsWith(root + "/", StringComparison.Ordinal);
    }

    private static bool IsBusinessDocument(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("@type", out var type)) return true;
        static bool Accepted(string? name)
        {
            if (name is null) return false;
            if (name.StartsWith("https://schema.org/", StringComparison.OrdinalIgnoreCase) || name.StartsWith("http://schema.org/", StringComparison.OrdinalIgnoreCase)) name = name[(name.LastIndexOf('/') + 1)..];
            return name.EndsWith("Business", StringComparison.OrdinalIgnoreCase) || name.EndsWith("Restaurant", StringComparison.OrdinalIgnoreCase) ||
                new[] { "Organization", "Store", "FoodEstablishment", "ProfessionalService", "Physician", "MedicalClinic" }.Contains(name, StringComparer.OrdinalIgnoreCase);
        }
        return type.ValueKind == JsonValueKind.String ? Accepted(type.GetString()) :
            type.ValueKind == JsonValueKind.Array && type.EnumerateArray().Any(item => item.ValueKind == JsonValueKind.String && Accepted(item.GetString()));
    }

    private static bool TryResolve(JsonElement element, string selector, out JsonElement value)
    {
        value = element;
        foreach (Match token in Regex.Matches(selector[1..], @"\.([A-Za-z_@][A-Za-z0-9_@-]*)|\[([0-9]{1,4})\]", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50)))
        {
            if (token.Groups[1].Success)
            {
                if (value.ValueKind != JsonValueKind.Object || !value.TryGetProperty(token.Groups[1].Value, out var property)) return false;
                value = property;
            }
            else
            {
                var index = int.Parse(token.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture);
                if (value.ValueKind != JsonValueKind.Array || index >= value.GetArrayLength()) return false;
                value = value[index];
            }
        }
        return true;
    }
}
