namespace Application;
public sealed record AuditEntry(string EntityId, string Category, string Action, int? Revision, string ActorId, DateTimeOffset OccurredAt, string? Evidence);

public static class AuditEvidenceSanitizer
{
    private static readonly System.Text.RegularExpressions.Regex SecretAssignment = new(
        @"(?i)\b(authorization\s*[:=]\s*bearer|bearer|access[_-]?token|refresh[_-]?token|token|password|passwd|secret|api[_-]?key|cookie|set-cookie)\s*[:=]?\s*(?:bearer\s+)?(?:""[^""]*""|'[^']*'|[^\s,;&]+)",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant | System.Text.RegularExpressions.RegexOptions.Compiled,
        TimeSpan.FromMilliseconds(50));

    public static string? SanitizeEvidence(string? evidence)
    {
        if (string.IsNullOrEmpty(evidence)) return evidence;
        try { return SecretAssignment.Replace(evidence, match => $"{match.Groups[1].Value}=[REDACTED]"); }
        catch (System.Text.RegularExpressions.RegexMatchTimeoutException) { return "[مستندات حذف شد]"; }
    }
}

public interface IAuditQuery
{
    Task<IReadOnlyList<AuditEntry>> List(CancellationToken ct);
    Task<PageResult<AuditEntry>> Page(int page, int pageSize, string search, CancellationToken ct);
    Task<PageResult<AuditEntry>> SourcePage(Guid sourceId, int page, int pageSize, CancellationToken ct);
}
