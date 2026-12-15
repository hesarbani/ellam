using System.Text.RegularExpressions;

namespace Application;

public sealed record ExtractedFieldInput(string Name, string RawValue, string? NormalizedValue, string Evidence, string Method, decimal? Confidence);
public sealed record ExtractedEntityInput(Guid SourceId, int SourceRevision, string SourceUrl, string EntityType, string SourceEntityKey, IReadOnlyList<ExtractedFieldInput> Fields);

public static class ExtractedEntityValidation
{
    private static readonly Regex Token = new("^[a-z][a-z0-9_-]{0,63}$", RegexOptions.CultureInvariant);
    public static bool IsValid(ExtractedEntityInput input)
    {
        if (input.SourceId == Guid.Empty || input.SourceRevision < 1 || string.IsNullOrWhiteSpace(input.SourceUrl) || input.SourceUrl.Length > 1000 ||
            input.EntityType is null || !Token.IsMatch(input.EntityType) || string.IsNullOrWhiteSpace(input.SourceEntityKey) || input.SourceEntityKey.Length > 500 ||
            input.SourceEntityKey.Any(char.IsControl) || input.Fields is null || input.Fields.Count is < 1 or > 100) return false;
        return input.Fields.All(field => field is not null && field.Name is not null && Token.IsMatch(field.Name) &&
            !string.IsNullOrWhiteSpace(field.RawValue) && field.RawValue.Length <= 2000 && (field.NormalizedValue?.Length ?? 0) <= 2000 &&
            !string.IsNullOrWhiteSpace(field.Evidence) && field.Evidence.Length <= 4000 && field.Evidence.Contains(field.RawValue, StringComparison.Ordinal) &&
            !string.IsNullOrWhiteSpace(field.Method) && field.Method.Length <= 50 && !field.Method.Any(char.IsControl) &&
            (field.Confidence is null || field.Confidence is >= 0 and <= 1 && decimal.Round(field.Confidence.Value, 3) == field.Confidence));
    }
}
