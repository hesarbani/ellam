using System.Text;
using System.Text.RegularExpressions;

namespace Application;

public sealed record DivarCategoryEvidence(string Name, string? Url);
public sealed record DivarAdvertisementObservation(Guid SourceId, int SourceRevision, int AccessRevision,
    string Url, string Title, string? Description, string ContactState, IReadOnlyList<string> Phones,
    IReadOnlyList<DivarCategoryEvidence> CategoryPath);
public enum DivarAdvertisementDisposition { Saved, ChatOnly, Unavailable, Invalid, SourceChanged }
public sealed record DivarAdvertisementResult(DivarAdvertisementDisposition Disposition, Guid? AdvertisementId = null);

public static partial class DivarAdvertisementValidation
{
    [GeneratedRegex("^/v/[^/]+/([A-Za-z0-9_-]{1,80})/?$")]
    private static partial Regex AdPath();
    [GeneratedRegex("^0[1-9][0-9]{9}$")]
    private static partial Regex PhonePattern();

    public static bool TryNormalize(DivarAdvertisementObservation observation, out string externalId, out string[] phones)
    {
        externalId = ""; phones = [];
        if (observation.SourceId == Guid.Empty || observation.SourceRevision <= 0 || observation.AccessRevision <= 0 ||
            observation.Url is null || observation.Url.Length > 1000 || !Uri.TryCreate(observation.Url, UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort || uri.IdnHost != "divar.ir" ||
            uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0 ||
            uri.AbsolutePath.Contains("%2f", StringComparison.OrdinalIgnoreCase) || uri.AbsolutePath.Contains("%5c", StringComparison.OrdinalIgnoreCase) ||
            uri.AbsolutePath.Contains("%25", StringComparison.OrdinalIgnoreCase)) return false;
        var match = AdPath().Match(uri.AbsolutePath);
        if (!match.Success || string.IsNullOrWhiteSpace(observation.Title) || observation.Title.Length > 1000 ||
            observation.Title.Any(char.IsControl) || observation.Description?.Length > 16000 ||
            observation.Phones is null || observation.Phones.Count is < 1 or > 20 ||
            observation.CategoryPath is null || observation.CategoryPath.Count > 10) return false;
        var normalized = new HashSet<string>(StringComparer.Ordinal);
        foreach (var raw in observation.Phones)
        {
            if (string.IsNullOrWhiteSpace(raw) || raw.Length > 40) return false;
            var value = new StringBuilder();
            foreach (var c in raw.Trim())
            {
                if (c is >= '۰' and <= '۹') value.Append((char)('0' + c - '۰'));
                else if (c is >= '٠' and <= '٩') value.Append((char)('0' + c - '٠'));
                else if (c is >= '0' and <= '9' || c == '+') value.Append(c);
                else if (c is not (' ' or '-' or '(' or ')')) return false;
            }
            var number = value.ToString();
            if (number.StartsWith("+98", StringComparison.Ordinal)) number = "0" + number[3..];
            else if (number.StartsWith("0098", StringComparison.Ordinal)) number = "0" + number[4..];
            if (!PhonePattern().IsMatch(number)) return false;
            normalized.Add(number);
        }
        foreach (var category in observation.CategoryPath)
        {
            if (category is null || string.IsNullOrWhiteSpace(category.Name) || category.Name.Length > 150 || category.Name.Any(char.IsControl)) return false;
            if (category.Url is not null && (category.Url.Length > 1000 || !Uri.TryCreate(category.Url, UriKind.Absolute, out var catUri) ||
                catUri.Scheme != Uri.UriSchemeHttps || !catUri.IsDefaultPort || catUri.IdnHost != "divar.ir" ||
                catUri.UserInfo.Length != 0 || catUri.Query.Length != 0 || catUri.Fragment.Length != 0 ||
                !catUri.AbsolutePath.StartsWith("/s/", StringComparison.Ordinal) ||
                catUri.AbsolutePath.Contains("%2f", StringComparison.OrdinalIgnoreCase) || catUri.AbsolutePath.Contains("%5c", StringComparison.OrdinalIgnoreCase) ||
                catUri.AbsolutePath.Contains("%25", StringComparison.OrdinalIgnoreCase))) return false;
        }
        externalId = match.Groups[1].Value; phones = normalized.ToArray(); return true;
    }
}
