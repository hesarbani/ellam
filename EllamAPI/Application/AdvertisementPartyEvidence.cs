namespace Application;

public enum AdvertisementPartyKind { NeedsReview, Person, Business }
public sealed record AdvertisementPartyEvidence(string Field, string Value, string? NameField, string? NameValue,
    string? Address = null, double? Latitude = null, double? Longitude = null, string? City = null, string? Province = null);

// Input must come from an approved, same-ad browser observation. A generic
// category label, phone, title or mere chat button is never seller evidence.
public static class AdvertisementPartyEvidencePolicy
{
    public static AdvertisementPartyKind Classify(AdvertisementPartyEvidence? evidence)
    {
        if (evidence?.Field == "divar_pro_profile")
            return IsValidProUrl(evidence.Value) && ValidName(evidence)
                ? AdvertisementPartyKind.Business : AdvertisementPartyKind.NeedsReview;
        if (evidence is null || evidence.Field != "advertiser_type") return AdvertisementPartyKind.NeedsReview;
        var value = (evidence.Value ?? "").Trim();
        if (value is "شخصی" or "شخص حقیقی") return AdvertisementPartyKind.Person;
        if (value is not ("تجاری" or "کسب‌وکار" or "کسب و کار")) return AdvertisementPartyKind.NeedsReview;
        return ValidName(evidence)
            ? AdvertisementPartyKind.Business : AdvertisementPartyKind.NeedsReview;
    }

    private static bool ValidName(AdvertisementPartyEvidence evidence)
    {
        var name = evidence.NameValue?.Trim();
        return evidence.NameField == "advertiser_name" && name is { Length: > 0 and <= 150 } && !name.Any(char.IsControl);
    }

    public static bool IsValidProUrl(string? value)
    {
        if (value is null || value.Length > 100 || !Uri.TryCreate(value, UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort || uri.IdnHost != "divar.ir" ||
            uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0) return false;
        var path = uri.AbsolutePath;
        if (!path.StartsWith("/pro/", StringComparison.Ordinal)) return false;
        var id = path[5..];
        return id.Length is > 0 and <= 80 && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_') &&
            value == "https://divar.ir/pro/" + id;
    }
}
