using System.Text;
using System.Text.Json;
using Application;
using Domain;

namespace EllamAPI.BackgroundJobs;

public sealed record SiteStructureValidationResult(bool Validated, string Code, int SampleCount, int ConfirmedCount);

// Compares rule extraction to the independent ordinary crawler on actual pages.
// A structure-only model sample is not enough to prove the meaning of a field.
public static class SiteStructureValidation
{
    // Link presence alone cannot establish that a navigation link is a business
    // or a category. Compare every selected URL against independently classified
    // crawler evidence on at least three distinct holdout pages.
    public static SiteStructureValidationResult EvaluateLinks(WebsiteProfileVersion proposal, DiscoverySource source, IReadOnlyList<PreviewObservation> observations)
    {
        var confirmed = new HashSet<string>(StringComparer.Ordinal);
        SiteStructureValidationResult Result(string code) => new(code == "VALIDATED", code, observations.Count, confirmed.Count);
        if (!WebsiteProfileRules.IsValid(proposal.RulesJson)) return Result("UNSUPPORTED_FIELDS");
        using var rules = JsonDocument.Parse(proposal.RulesJson);
        var types = rules.RootElement.GetProperty("pageTypes").EnumerateArray().Select(x => x.GetProperty("name").GetString()).Distinct(StringComparer.Ordinal).ToArray();
        var fields = rules.RootElement.GetProperty("fields").EnumerateArray().ToArray();
        if (types.Length != 1 || types[0] is not ("Listing" or "Category") || fields.Length == 0 ||
            fields.Any(x => x.GetProperty("method").GetString() != "css" || x.GetProperty("name").GetString() is not ("detail_link" or "category_link")) ||
            types[0] == "Listing" && !fields.Any(x => x.GetProperty("name").GetString() == "detail_link")) return Result("UNSUPPORTED_FIELDS");
        if (observations.Count < 3) return Result("INSUFFICIENT_SAMPLES");
        var candidate = new WebsiteProfileVersion { SourceId = proposal.SourceId, SourceRevision = proposal.SourceRevision, RulesJson = proposal.RulesJson, IsActive = true, ApprovedBy = "system:site-structure-validation", ApprovedAt = DateTimeOffset.UtcNow };
        foreach (var observation in observations)
        {
            if (!WebsiteProfileExecutor.HasSpecificPageScope(candidate, observation.SourceUrl) || !WebsiteProfileExecutor.Execute(candidate, source, observation.SourceUrl, []).Applicable) continue;
            // Classify independently of the model's answer and proposed rules.
            // Match the indexer's precedence; no positive evidence means that
            // the predicted type is unproven, not that it is correct.
            var observedType = observation.IsBusinessDetail ? "BusinessDetail" :
                (observation.CategoryListingLinks?.Length ?? 0) > 0 ? "Listing" :
                (observation.CategoryPaths?.Length ?? 0) > 0 ? "Category" : null;
            if (observedType is null) return Result("PAGE_TYPE_UNVERIFIABLE");
            if (types[0] != observedType) return Result("PAGE_TYPE_MISMATCH");
            foreach (var field in fields)
            {
                var name = field.GetProperty("name").GetString()!;
                if (observation.ProfileLinkValues is null || !observation.ProfileLinkValues.TryGetValue(name, out var actual) || actual.Length == 0) return Result("FIELD_MISMATCH");
                var expected = name == "detail_link" ? (observation.CategoryListingLinks ?? []).Select(x => x.Url) : (observation.CategoryPaths ?? []).SelectMany(x => x).Select(x => x.Url).OfType<string>();
                var independent = expected.Where(x => SafeLink(x, source.BaseUrl)).Select(CanonicalLink).ToHashSet(StringComparer.Ordinal);
                if (independent.Count == 0) return Result("FIELD_UNVERIFIABLE");
                if (actual.Any(x => !SafeLink(x.Url, source.BaseUrl) || !independent.Contains(CanonicalLink(x.Url)))) return Result("FIELD_MISMATCH");
            }
            confirmed.Add(CanonicalLink(observation.SourceUrl));
        }
        return Result(confirmed.Count >= 3 ? "VALIDATED" : "INSUFFICIENT_CONFIRMED");
    }
    private static bool SafeLink(string url, string origin)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var target) || !Uri.TryCreate(origin, UriKind.Absolute, out var basis) || target.Scheme != Uri.UriSchemeHttps || !target.IsDefaultPort || !string.IsNullOrEmpty(target.UserInfo) || !string.Equals(target.IdnHost, basis.IdnHost, StringComparison.OrdinalIgnoreCase)) return false;
        var path = target.AbsolutePath; var root = basis.AbsolutePath.TrimEnd('/');
        return !path.Contains("%2f", StringComparison.OrdinalIgnoreCase) && !path.Contains("%5c", StringComparison.OrdinalIgnoreCase) && !path.Contains("%25", StringComparison.OrdinalIgnoreCase) && (root.Length == 0 || path == root || path.StartsWith(root + "/", StringComparison.Ordinal));
    }
    private static string CanonicalLink(string url) => new UriBuilder(url) { Fragment = "" }.Uri.AbsoluteUri;
    public static bool CanAutoApprove(WebsiteProfileVersion proposal, DiscoverySource source, IReadOnlyList<PreviewObservation> observations)
        => Evaluate(proposal, source, observations).Validated;

    public static SiteStructureValidationResult Evaluate(WebsiteProfileVersion proposal, DiscoverySource source, IReadOnlyList<PreviewObservation> observations)
    {
        var confirmed = new HashSet<string>(StringComparer.Ordinal);
        SiteStructureValidationResult Result(string code) => new(code == "VALIDATED", code, observations.Count, confirmed.Count);
        // Every proposed field must be compared; do not activate unproven fields
        // just because some other fields match on the holdout pages.
        var proposedFields = GetSupportedFields(proposal.RulesJson);
        if (proposedFields is null) return Result("UNSUPPORTED_FIELDS");
        if (observations.Count < 3) return Result("INSUFFICIENT_SAMPLES");
        var candidate = new WebsiteProfileVersion { SourceId = proposal.SourceId, SourceRevision = proposal.SourceRevision, RulesJson = proposal.RulesJson, IsActive = true, ApprovedBy = "system:site-structure-validation", ApprovedAt = DateTimeOffset.UtcNow };
        var scoped = 0;
        foreach (var baseline in observations)
        {
            if (!WebsiteProfileExecutor.HasSpecificPageScope(candidate, baseline.SourceUrl)) continue;
            scoped++;
            var execution = WebsiteProfileExecutor.Execute(candidate, source, baseline.SourceUrl, baseline.ProfileJsonDocuments ?? []);
            if (!execution.Applicable) continue;
            var mapped = ProfileBusinessMapper.Apply(baseline with { IsBusinessDetail = false }, execution);
            var independent = IndependentBusiness(baseline);
            if (independent is null) { if (mapped.IsBusinessDetail) return Result("FALSE_POSITIVE"); continue; }
            if (!mapped.IsBusinessDetail || !Same(mapped.BusinessName, independent.Value.Name)) return Result("NAME_MISMATCH");
            foreach (var field in proposedFields)
            {
                if (field == "name") continue;
                var (actual, expected) = field switch
                {
                    "phone" => (mapped.Phones, independent.Value.Phones),
                    "email" => (ToArray(mapped.Email), independent.Value.Emails),
                    "address" => (ToArray(mapped.Address), independent.Value.Addresses),
                    "website" => (ToArray(mapped.Website), independent.Value.Websites),
                    "city" => (ToArray(mapped.City), independent.Value.Cities),
                    "category" => (ToArray(mapped.Category), independent.Value.Categories),
                    _ => (Array.Empty<string>(), Array.Empty<string>())
                };
                if (expected.Length == 0) return Result("FIELD_UNVERIFIABLE");
                if (actual.Length == 0 || actual.Any(value => !expected.Any(reference => field == "phone" ? SamePhone(value, reference) : Same(value, reference))))
                    return Result(field is "phone" or "email" or "address" ? "CONTACT_MISMATCH" : "FIELD_MISMATCH");
            }
            // Multiple aliases for the same business do not constitute independent evidence.
            confirmed.Add(Normalize(independent.Value.Name));
        }
        return Result(scoped == 0 ? "NO_SCOPED_SAMPLES" : confirmed.Count >= 3 ? "VALIDATED" : "INSUFFICIENT_CONFIRMED");
    }
    private static HashSet<string>? GetSupportedFields(string rulesJson)
    {
        try
        {
            using var document = JsonDocument.Parse(rulesJson);
            var fields = document.RootElement.GetProperty("fields");
            if (fields.ValueKind != JsonValueKind.Array || !WebsiteProfileRules.IsValid(rulesJson)) return null;
            var names = fields.EnumerateArray().Select(field => field.GetProperty("name").GetString()!).ToHashSet(StringComparer.Ordinal);
            string[] supported = ["name", "phone", "email", "address", "city", "category", "website"];
            return names.Contains("name") && names.Overlaps(["phone", "email", "address"]) && names.IsSubsetOf(supported) ? names : null;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException) { return null; }
    }
    private static string[] ToArray(string? value) => string.IsNullOrWhiteSpace(value) ? [] : [value];
    private static (string Name, string[] Phones, string[] Addresses, string[] Emails, string[] Websites, string[] Cities, string[] Categories)? IndependentBusiness(PreviewObservation baseline)
    {
        if (baseline.IsBusinessDetail && !string.IsNullOrWhiteSpace(baseline.BusinessName))
            return (baseline.BusinessName, baseline.Phones ?? [], ToArray(baseline.Address), ToArray(baseline.Email), ToArray(baseline.Website), ToArray(baseline.City), ToArray(baseline.Category));
        var entities = (baseline.StructuredEntities ?? []).Where(x => x.EntityType == "organization").ToArray();
        if (entities.Length != 1 || !SamePage(entities[0].SourceEntityKey, baseline.SourceUrl)) return null;
        var fields = entities[0].Fields ?? [];
        string[] Values(params string[] names) => fields.Where(x => names.Contains(x.Name, StringComparer.Ordinal) && x.Method == "jsonld" && !string.IsNullOrWhiteSpace(x.RawValue)).Select(x => x.RawValue.Trim()).Distinct(StringComparer.Ordinal).ToArray();
        var names = Values("name"); var phones = Values("telephone", "phone"); var addresses = Values("address", "street_address"); var emails = Values("email");
        return names.Length == 1 && (phones.Length > 0 || addresses.Length > 0 || emails.Length > 0) ? (names[0], phones, addresses, emails, Values("website", "url"), Values("city", "addressLocality"), Values("category")) : null;
    }
    private static bool SamePage(string key, string url)
    {
        if (!Uri.TryCreate(key, UriKind.Absolute, out var a) || !Uri.TryCreate(url, UriKind.Absolute, out var b) || a.Scheme != Uri.UriSchemeHttps || b.Scheme != Uri.UriSchemeHttps || !string.IsNullOrEmpty(a.Query) || !string.IsNullOrEmpty(b.Query) || !string.IsNullOrEmpty(a.UserInfo) || !string.IsNullOrEmpty(b.UserInfo)) return false;
        return a.Port == b.Port && string.Equals(a.IdnHost, b.IdnHost, StringComparison.OrdinalIgnoreCase) && a.AbsolutePath == b.AbsolutePath && a.AbsolutePath != "/";
    }
    private static bool Same(string? left, string? right) => !string.IsNullOrWhiteSpace(left) && !string.IsNullOrWhiteSpace(right) && string.Equals(Normalize(left), Normalize(right), StringComparison.OrdinalIgnoreCase);
    private static string Normalize(string value) => string.Join(' ', value.Normalize(NormalizationForm.FormKC).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).Trim();
    private static bool SamePhone(string? left, string? right)
    {
        static string Digits(string? value) => string.Concat((value ?? "").Where(char.IsDigit).Select(c => char.GetNumericValue(c) is >= 0 and <= 9 ? (char)('0' + (int)char.GetNumericValue(c)) : c));
        var a = Digits(left); return a.Length >= 7 && a == Digits(right);
    }
}
