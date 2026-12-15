using Application;
using Domain;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using System.Data;

namespace Infrastrcuture;

public sealed class ContactConsentEvaluator(EllamDbContext db) : IContactConsentEvaluator
{
    public async Task<ConsentEvaluation> Evaluate(Guid contactId, PermissionChannel channel, string? purpose, CancellationToken ct)
    {
        if (contactId == Guid.Empty || !Enum.IsDefined(channel) || string.IsNullOrWhiteSpace(purpose) || purpose.Length > 100 || purpose != purpose.Trim())
            return ConsentEvaluation.InvalidRequest;

        // BIN2 plus byte length avoids SQL Server's case and trailing-space equivalences.
        // Only two latest records are needed: a timestamp tie is ambiguous and rejected.
        var rows = await db.Database.SqlQueryRaw<ConsentReadRow>("""
            SELECT c.DoNotContact, p.Id AS PermissionId, p.Purpose, p.RecordedAt, p.Decision
            FROM dbo.Contacts AS c
            OUTER APPLY (
                SELECT TOP (2) Id, Purpose, RecordedAt, Decision
                FROM dbo.ContactPermissions
                WHERE ContactId = c.Id AND Channel = @channel
                  AND Purpose COLLATE Latin1_General_100_BIN2 = @purpose COLLATE Latin1_General_100_BIN2
                  AND DATALENGTH(Purpose) = DATALENGTH(@purpose)
                ORDER BY RecordedAt DESC, Id DESC
            ) AS p
            WHERE c.Id = @contactId
            """, new SqlParameter("@contactId", SqlDbType.UniqueIdentifier) { Value = contactId },
                 new SqlParameter("@channel", SqlDbType.Int) { Value = (int)channel },
                 new SqlParameter("@purpose", SqlDbType.NVarChar, 100) { Value = purpose }).ToListAsync(ct);
        if (rows.Count == 0) return ConsentEvaluation.ContactMissing;
        if (rows[0].DoNotContact) return ConsentEvaluation.Suppressed;
        var relevant = rows.Where(p => p.PermissionId.HasValue && string.Equals(p.Purpose, purpose, StringComparison.Ordinal)).ToList();
        if (relevant.Count == 0) return ConsentEvaluation.NoConsent;
        var latestTime = relevant.Max(p => p.RecordedAt);
        var latest = relevant.Where(p => p.RecordedAt == latestTime).ToList();
        if (latest.Count != 1) return ConsentEvaluation.Ambiguous;
        return latest[0].Decision switch
        {
            PermissionDecision.Granted => ConsentEvaluation.Allowed,
            PermissionDecision.Revoked => ConsentEvaluation.Revoked,
            _ => ConsentEvaluation.Ambiguous
        };
    }

    private sealed class ConsentReadRow
    {
        public bool DoNotContact { get; set; }
        public Guid? PermissionId { get; set; }
        public string? Purpose { get; set; }
        public DateTimeOffset? RecordedAt { get; set; }
        public PermissionDecision? Decision { get; set; }
    }
}
