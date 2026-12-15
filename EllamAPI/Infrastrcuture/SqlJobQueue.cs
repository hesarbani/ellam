using Application;
using Domain;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Infrastrcuture;

public sealed class SqlJobQueue(EllamDbContext db) : IJobQueue
{
    public async Task<Guid> EnqueueAsync(string kind, string key, string payload, DateTimeOffset availableAt, CancellationToken ct = default)
    {
        if (!JobKind.IsValid(kind) || string.IsNullOrWhiteSpace(key) || key.Length > 200 || payload is null || payload.Length > 32768)
            throw new ArgumentException("Invalid queue item.");
        var item = new QueuedJob { Kind = kind, IdempotencyKey = key, Payload = payload, AvailableAt = availableAt };
        // SaveChanges on the shared context would also flush unrelated business
        // changes and could mistake their unique-key violations for this job's.
        // The parameterized insert enlists in the caller's EF transaction without
        // touching other tracked entities.
        try
        {
            await db.Database.ExecuteSqlInterpolatedAsync($@"INSERT INTO [QueuedJobs]
                ([Id],[Kind],[IdempotencyKey],[Payload],[Status],[Attempts],[AvailableAt],[CreatedAt],[LeaseSafeToRetry])
                VALUES ({item.Id},{item.Kind},{item.IdempotencyKey},{item.Payload},{(int)item.Status},{item.Attempts},{item.AvailableAt},{item.CreatedAt},{item.LeaseSafeToRetry})", ct);
            return item.Id;
        }
        catch (SqlException ex) when (ex.Number is 2601 or 2627)
        {
            var existing = await db.QueuedJobs.AsNoTracking().SingleAsync(x => x.Kind == kind && x.IdempotencyKey == key, ct);
            // SQL Server collations can compare different strings as equal, and
            // even binary collations ignore trailing spaces in equality. Never
            // report a different caller-supplied key as the same operation.
            if (!string.Equals(existing.IdempotencyKey, key, StringComparison.Ordinal))
                throw new InvalidOperationException("Idempotency key conflicts with a different stored key.");
            if (existing.Payload != payload) throw new InvalidOperationException("Idempotency key already belongs to a different payload.");
            return existing.Id;
        }
    }

    public async Task<JobLease?> ClaimAsync(string kind, TimeSpan leaseDuration, bool expiredLeaseIsSafeToRetry, int maxAttempts = 5, CancellationToken ct = default)
    {
        var seconds = DurationSeconds(leaseDuration);
        if (!JobKind.IsValid(kind) || maxAttempts < 1) throw new ArgumentException("Invalid claim settings.");
        // Reclaiming an ambiguous side effect automatically is unsafe. Only explicitly
        // idempotent handlers may opt in to retry after a crash or expired lease.
        // A crashing idempotent handler must not be restarted in a tight loop.
        // Use SQL Server's clock, as for claims and retry scheduling, and add
        // per-row jitter so recovered jobs do not all become eligible at once.
        await db.Database.ExecuteSqlInterpolatedAsync($@"UPDATE [QueuedJobs] SET
            [Status]=CASE WHEN {expiredLeaseIsSafeToRetry} = 1 AND [LeaseSafeToRetry]=1 AND [Attempts] >= {maxAttempts} THEN {(int)QueuedJobStatus.DeadLetter}
                WHEN {expiredLeaseIsSafeToRetry} = 1 AND [LeaseSafeToRetry]=1 THEN {(int)QueuedJobStatus.Pending} ELSE {(int)QueuedJobStatus.NeedsReview} END,
            [AvailableAt]=CASE WHEN {expiredLeaseIsSafeToRetry} = 1 AND [LeaseSafeToRetry]=1 AND [Attempts] < {maxAttempts}
                THEN DATEADD(second, POWER(CAST(2 AS int), CASE WHEN [Attempts] > 10 THEN 10 WHEN [Attempts] < 0 THEN 0 ELSE [Attempts] END) + ((CHECKSUM(NEWID()) & 2147483647) % 5), SYSDATETIMEOFFSET())
                ELSE [AvailableAt] END,
            [LeaseToken]=NULL, [LeaseExpiresAt]=NULL, [LeaseSafeToRetry]=0, [LastErrorCode]={"LEASE_EXPIRED"}
            WHERE [Kind]={kind} AND [Status]={(int)QueuedJobStatus.Leased} AND [LeaseExpiresAt] <= SYSDATETIMEOFFSET()", ct);
        // The configured attempt limit can be reduced between deployments. Pending
        // retries that already reached the new limit must not run once more.
        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE [QueuedJobs] SET [Status]={(int)QueuedJobStatus.DeadLetter}, [LastErrorCode]={"ATTEMPT_LIMIT"} WHERE [Kind]={kind} AND [Status]={(int)QueuedJobStatus.Pending} AND [Attempts] >= {maxAttempts}", ct);
        var token = Guid.NewGuid();
        var connection = db.Database.GetDbConnection();
        var close = connection.State != System.Data.ConnectionState.Open;
        if (close) await connection.OpenAsync(ct);
        try
        {
            await using var cmd = connection.CreateCommand();
            // The connection may already be enlisted in an EF transaction. Raw
            // commands must explicitly join it or SqlClient rejects the claim.
            cmd.Transaction = db.Database.CurrentTransaction?.GetDbTransaction();
            // SQL Server keeps the isolation level on the session after a prior
            // serializable transaction. READPAST cannot run at that level. Reset
            // it for standalone claims; never alter a caller-owned transaction.
            cmd.CommandText = (cmd.Transaction is null ? "SET TRANSACTION ISOLATION LEVEL READ COMMITTED;" : "") + @";WITH candidate AS (SELECT TOP (1) * FROM [QueuedJobs] WITH (UPDLOCK, READPAST, READCOMMITTEDLOCK) WHERE [Kind]=@kind AND [Status]=0 AND [Attempts]<@maxAttempts AND [AvailableAt]<=SYSDATETIMEOFFSET() ORDER BY [AvailableAt], [CreatedAt], [Id]) UPDATE candidate SET [Status]=1, [Attempts]=[Attempts]+1, [LeaseToken]=@token, [LeaseSafeToRetry]=@safeToRetry, [LeaseExpiresAt]=DATEADD(second,@seconds,SYSDATETIMEOFFSET()) OUTPUT inserted.[Id], inserted.[Kind], inserted.[IdempotencyKey], inserted.[Payload], inserted.[Attempts], inserted.[LeaseExpiresAt];";
            cmd.Parameters.Add(new SqlParameter("@kind", kind)); cmd.Parameters.Add(new SqlParameter("@token", token)); cmd.Parameters.Add(new SqlParameter("@seconds", seconds)); cmd.Parameters.Add(new SqlParameter("@maxAttempts", maxAttempts)); cmd.Parameters.Add(new SqlParameter("@safeToRetry", expiredLeaseIsSafeToRetry));
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            return await reader.ReadAsync(ct) ? new JobLease(reader.GetGuid(0), token, reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetInt32(4), reader.GetFieldValue<DateTimeOffset>(5)) : null;
        }
        finally { if (close) await connection.CloseAsync(); }
    }

    public async Task<bool> RenewAsync(JobLease lease, TimeSpan leaseDuration, CancellationToken ct = default)
    {
        var seconds = DurationSeconds(leaseDuration);
        return await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE [QueuedJobs] SET [LeaseExpiresAt]=DATEADD(second,{seconds},SYSDATETIMEOFFSET()) WHERE [Id]={lease.Id} AND [Status]={(int)QueuedJobStatus.Leased} AND [LeaseToken]={lease.Token} AND [LeaseExpiresAt]>SYSDATETIMEOFFSET()", ct) == 1;
    }
    public async Task<bool> CompleteAsync(JobLease lease, CancellationToken ct = default) =>
        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE [QueuedJobs] SET [Status]={(int)QueuedJobStatus.Completed}, [CompletedAt]=SYSDATETIMEOFFSET(), [LeaseToken]=NULL, [LeaseExpiresAt]=NULL, [LeaseSafeToRetry]=0 WHERE [Id]={lease.Id} AND [Status]={(int)QueuedJobStatus.Leased} AND [LeaseToken]={lease.Token} AND [LeaseExpiresAt]>SYSDATETIMEOFFSET()", ct) == 1;

    public async Task<bool> YieldAsync(JobLease lease, CancellationToken ct = default) =>
        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE [QueuedJobs] SET [Status]={(int)QueuedJobStatus.Pending}, [AvailableAt]=SYSDATETIMEOFFSET(), [Attempts]=0, [LastErrorCode]=NULL, [LeaseToken]=NULL, [LeaseExpiresAt]=NULL, [LeaseSafeToRetry]=0 WHERE [Id]={lease.Id} AND [Status]={(int)QueuedJobStatus.Leased} AND [LeaseToken]={lease.Token} AND [LeaseSafeToRetry]=1 AND [LeaseExpiresAt]>SYSDATETIMEOFFSET()", ct) == 1;

    public async Task<bool> DeferAsync(JobLease lease, TimeSpan delay, CancellationToken ct = default)
    {
        if (delay.TotalSeconds is < 1 or > 86400 || delay.TotalSeconds != Math.Truncate(delay.TotalSeconds)) throw new ArgumentOutOfRangeException(nameof(delay));
        var seconds = (int)delay.TotalSeconds;
        return await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE [QueuedJobs] SET [Status]={(int)QueuedJobStatus.Pending}, [AvailableAt]=DATEADD(second,{seconds},SYSDATETIMEOFFSET()), [Attempts]=CASE WHEN [Attempts]>0 THEN [Attempts]-1 ELSE 0 END, [LastErrorCode]=NULL, [LeaseToken]=NULL, [LeaseExpiresAt]=NULL, [LeaseSafeToRetry]=0 WHERE [Id]={lease.Id} AND [Status]={(int)QueuedJobStatus.Leased} AND [LeaseToken]={lease.Token} AND [LeaseSafeToRetry]=1 AND [LeaseExpiresAt]>SYSDATETIMEOFFSET()", ct) == 1;
    }

    public async Task<bool> FailAsync(JobLease lease, JobFailure failure, string errorCode, int maxAttempts, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(errorCode) || errorCode.Length > 100 || errorCode.Any(c => !(c is >= 'A' and <= 'Z' or >= '0' and <= '9' or '_')) || maxAttempts < 1 || !Enum.IsDefined(failure)) throw new ArgumentException("Invalid failure details.");
        // Attempts in the persisted row are authoritative. A stale or malformed
        // lease must not alter the retry limit or the backoff calculation.
        var jitter = Random.Shared.Next(0, 5);
        return await db.Database.ExecuteSqlInterpolatedAsync($@"UPDATE [QueuedJobs] SET
            [Status]=CASE WHEN {failure == JobFailure.UnknownOutcome} = 1 THEN {(int)QueuedJobStatus.NeedsReview}
                WHEN {failure == JobFailure.Permanent} = 1 OR [Attempts] >= {maxAttempts} THEN {(int)QueuedJobStatus.DeadLetter}
                ELSE {(int)QueuedJobStatus.Pending} END,
            [AvailableAt]=DATEADD(second, POWER(CAST(2 AS int), CASE WHEN [Attempts] > 10 THEN 10 WHEN [Attempts] < 0 THEN 0 ELSE [Attempts] END) + {jitter}, SYSDATETIMEOFFSET()),
            [LastErrorCode]={errorCode}, [LeaseToken]=NULL, [LeaseExpiresAt]=NULL, [LeaseSafeToRetry]=0
            WHERE [Id]={lease.Id} AND [Status]={(int)QueuedJobStatus.Leased} AND [LeaseToken]={lease.Token} AND [LeaseExpiresAt]>SYSDATETIMEOFFSET()", ct) == 1;
    }
    private static int DurationSeconds(TimeSpan value) => value.TotalSeconds is >= 1 and <= 3600 && value.TotalSeconds == Math.Truncate(value.TotalSeconds) ? (int)value.TotalSeconds : throw new ArgumentOutOfRangeException(nameof(value));
}
