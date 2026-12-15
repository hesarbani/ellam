using System.Text.Json;
using System.Text.RegularExpressions;

namespace Application;

// A deliberately small data-only contract. Selectors are stored as untrusted
// text and are not executable code. No rules engine is enabled by this API.
public static class WebsiteProfileRules
{
    private static readonly Regex Name = new("^[A-Za-z][A-Za-z0-9_-]{0,63}$", RegexOptions.CultureInvariant);
    private static readonly string[] Methods = ["jsonld", "css", "xpath", "jsonpath"];

    public static bool IsValid(string? json)
    {
        if (string.IsNullOrWhiteSpace(json) || json.Length > 32000) return false;
        try
        {
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 8 });
            var root = doc.RootElement;
            if (!ObjectWithOnly(root, "schemaVersion", "pageTypes", "fields") || !root.TryGetProperty("schemaVersion", out var version) || version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out var n) || n != 1 ||
                !root.TryGetProperty("pageTypes", out var pages) || pages.ValueKind != JsonValueKind.Array || pages.GetArrayLength() > 50 ||
                !root.TryGetProperty("fields", out var fields) || fields.ValueKind != JsonValueKind.Array || fields.GetArrayLength() > 100) return false;
            var pageNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var page in pages.EnumerateArray())
            {
                if (!ObjectWithOnly(page, "name", "urlPrefix") || !Text(page, "name", 64, out var name) || !Name.IsMatch(name) || !pageNames.Add(name) ||
                    !Text(page, "urlPrefix", 500, out var prefix) || !prefix.StartsWith('/') || prefix.StartsWith("//") || prefix.Contains('\\') || prefix.Any(char.IsControl)) return false;
            }
            var fieldNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var field in fields.EnumerateArray())
            {
                if (!ObjectWithOnly(field, "name", "method", "selector") || !Text(field, "name", 64, out var name) || !Name.IsMatch(name) || !fieldNames.Add(name) ||
                    !Text(field, "method", 20, out var method) || !Methods.Contains(method, StringComparer.Ordinal) ||
                    !Text(field, "selector", 500, out var selector) || selector.Any(char.IsControl)) return false;
            }
            return true;
        }
        catch (JsonException) { return false; }
    }

    private static bool ObjectWithOnly(JsonElement element, params string[] allowed)
    {
        if (element.ValueKind != JsonValueKind.Object) return false;
        var found = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in element.EnumerateObject())
            if (!allowed.Contains(property.Name, StringComparer.Ordinal) || !found.Add(property.Name)) return false;
        return true;
    }
    private static bool Text(JsonElement element, string property, int maxLength, out string value)
    {
        value = "";
        if (!element.TryGetProperty(property, out var item) || item.ValueKind != JsonValueKind.String) return false;
        value = item.GetString() ?? "";
        return !string.IsNullOrWhiteSpace(value) && value.Length <= maxLength;
    }
}
