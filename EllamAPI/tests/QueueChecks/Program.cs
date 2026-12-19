using Application;
using Domain;
using Infrastrcuture;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using System.Diagnostics;
using System.Text.Json;

var sqlServer = args.Contains("--localdb") ? @"(localdb)\MSSQLLocalDB" : "localhost";
if (args.Length >= 2 && args[0] == "crash-fixture")
{
    var childOptions = new DbContextOptionsBuilder<EllamDbContext>()
        .UseSqlServer($"Server={sqlServer};Database={args[1]};Trusted_Connection=True;TrustServerCertificate=True").Options;
    await using var childDb = new EllamDbContext(childOptions);
    var lease = await new SqlJobQueue(childDb).ClaimAsync("process-crash", TimeSpan.FromSeconds(2), true)
        ?? throw new Exception("Child could not claim crash fixture");
    Console.WriteLine(JsonSerializer.Serialize(lease));
    await Console.Out.FlushAsync();
    await Task.Delay(Timeout.InfiniteTimeSpan);
    return;
}

var database = "EllamQueueTest_" + Guid.NewGuid().ToString("N");
var options = new DbContextOptionsBuilder<EllamDbContext>().UseSqlServer($"Server={sqlServer};Database={database};Trusted_Connection=True;TrustServerCertificate=True").Options;
EllamDbContext Create() => new(options);
static void Check(bool value, string message) { if (!value) throw new Exception(message); }
await using var db = Create();
try
{
    await db.Database.EnsureCreatedAsync();
    var queue = new SqlJobQueue(db);
    var now = DateTimeOffset.UtcNow.AddSeconds(-5);
    var caseId = await queue.EnqueueAsync("CaseKind", "one", "{}", now);
    Check(await queue.ClaimAsync("casekind", TimeSpan.FromSeconds(30), false) is null, "Case variant claimed a different kind");
    Check((await queue.ClaimAsync("CaseKind", TimeSpan.FromSeconds(30), false))?.Id == caseId, "Exact kind was not claimed");
    try
    {
        await db.Database.ExecuteSqlRawAsync("INSERT INTO [QueuedJobs] ([Id],[Kind],[IdempotencyKey],[Payload],[Status],[Attempts],[AvailableAt],[CreatedAt],[LeaseSafeToRetry]) VALUES (NEWID(), N'bad ', N'x', N'{{}}', 0, 0, SYSDATETIMEOFFSET(), SYSDATETIMEOFFSET(), 0)");
        throw new Exception("Invalid raw queue kind accepted");
    }
    catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number == 547) { }
    foreach (var invalidKind in new[] { "delivery ", " delivery", "deliv\u00e9ry", "delivery\t" })
    {
        try { await queue.EnqueueAsync(invalidKind, "one", "{}", now); throw new Exception("Invalid enqueue kind accepted"); }
        catch (ArgumentException) { }
        try { await queue.ClaimAsync(invalidKind, TimeSpan.FromSeconds(30), false); throw new Exception("Invalid claim kind accepted"); }
        catch (ArgumentException) { }
    }
    var trackedProduct = new Product { Name = "Unflushed product" };
    db.Products.Add(trackedProduct);
    var separateJob = await queue.EnqueueAsync("separate", "one", "{}", now);
    Check(db.Entry(trackedProduct).State == EntityState.Added && !await db.Products.AsNoTracking().AnyAsync(x => x.Id == trackedProduct.Id), "Enqueue flushed an unrelated tracked product");
    Check(separateJob == await queue.EnqueueAsync("separate", "one", "{}", now), "Duplicate enqueue failed with unrelated tracked changes");
    Check(db.Entry(trackedProduct).State == EntityState.Added, "Duplicate enqueue flushed an unrelated tracked product");
    db.Entry(trackedProduct).State = EntityState.Detached;
    await using (var duplicateTransaction = await db.Database.BeginTransactionAsync())
    {
        Check(separateJob == await queue.EnqueueAsync("separate", "one", "{}", now), "Duplicate enqueue in transaction failed");
        await duplicateTransaction.CommitAsync();
    }
    await using (var abortTransaction = await db.Database.BeginTransactionAsync())
    {
        await db.Database.ExecuteSqlRawAsync("SET XACT_ABORT ON");
        Check(separateJob == await queue.EnqueueAsync("separate", "one", "{}", now), "Duplicate enqueue with XACT_ABORT failed");
        Check(await db.Database.ExecuteSqlRawAsync("UPDATE [QueuedJobs] SET [LastErrorCode]=N'XACT_ABORT_TEST' WHERE [Id]={0}", separateJob) == 1, "Duplicate enqueue invalidated the business transaction");
        await abortTransaction.RollbackAsync();
    }
    await db.Database.ExecuteSqlRawAsync("SET XACT_ABORT OFF");
    var duplicateIds = await Task.WhenAll(Enumerable.Range(0, 12).Select(async _ => { await using var context = Create(); return await new SqlJobQueue(context).EnqueueAsync("concurrent-enqueue", "one", "{}", now); }));
    Check(duplicateIds.Distinct().Count() == 1, "Concurrent idempotent enqueue created different jobs");
    var rollbackProduct = new Product { Name = "Transactional product" };
    Guid rollbackJob;
    await using (var tx = await db.Database.BeginTransactionAsync())
    {
        db.Products.Add(rollbackProduct);
        await db.SaveChangesAsync();
        rollbackJob = await queue.EnqueueAsync("atomic-business", "one", "{}", now);
        await tx.RollbackAsync();
    }
    db.ChangeTracker.Clear();
    Check(!await db.Products.AsNoTracking().AnyAsync(x => x.Id == rollbackProduct.Id) && !await db.QueuedJobs.AsNoTracking().AnyAsync(x => x.Id == rollbackJob), "Business data and enqueue did not roll back together");
    var transactionId = await queue.EnqueueAsync("transaction", "one", "{}", now);
    await using (var transaction = await db.Database.BeginTransactionAsync())
    {
        var transactionalLease = await queue.ClaimAsync("transaction", TimeSpan.FromSeconds(30), false);
        Check(transactionalLease?.Id == transactionId, "Claim in EF transaction failed");
        await transaction.RollbackAsync();
    }
    var afterRollback = await db.QueuedJobs.AsNoTracking().SingleAsync(x => x.Id == transactionId);
    Check(afterRollback.Status == QueuedJobStatus.Pending && afterRollback.Attempts == 0 && afterRollback.LeaseToken == null, "Claim was not rolled back with EF transaction");
    var id = await queue.EnqueueAsync("race", "one", "{}", now);
    Check(id == await queue.EnqueueAsync("race", "one", "{}", now), "Idempotency failed");
    // SQL Server treats trailing spaces as equal even under a binary collation.
    // A collision must be explicit rather than silently returning another job.
    try { await queue.EnqueueAsync("race", "one ", "{}", now); throw new Exception("Distinct padded idempotency key was silently accepted"); }
    catch (InvalidOperationException ex) when (ex.Message.Contains("different stored key")) { }
    try { await queue.EnqueueAsync("race", "one", "{changed}", now); throw new Exception("Conflicting payload accepted"); }
    catch (InvalidOperationException ex) when (ex.Message.Contains("different payload")) { }
    var claims = await Task.WhenAll(Enumerable.Range(0, 20).Select(async _ => { await using var context = Create(); return await new SqlJobQueue(context).ClaimAsync("race", TimeSpan.FromSeconds(30), false); }));
    Check(claims.Count(x => x is not null) == 1, "Concurrent claim was not exclusive");
    var claim = claims.Single(x => x is not null)!;
    Check(await queue.RenewAsync(claim, TimeSpan.FromSeconds(30)), "Renew failed");
    Check(!await queue.CompleteAsync(claim with { Token = Guid.NewGuid() }), "Stale token completed job");
    Check(await queue.CompleteAsync(claim), "Completion failed");
    Check(!await queue.CompleteAsync(claim), "Duplicate completion succeeded");
    var longId = await queue.EnqueueAsync("fairness", "long", "{}", now);
    var longLease = (await queue.ClaimAsync("fairness", TimeSpan.FromSeconds(30), true))!;
    var waitingId = await queue.EnqueueAsync("fairness", "waiting", "{}", now);
    Check(!await queue.YieldAsync(longLease with { Token = Guid.NewGuid() }), "Stale lease yielded");
    Check(await queue.YieldAsync(longLease), "Checkpoint yield failed");
    Check(!await queue.CompleteAsync(longLease), "Yielded lease completed");
    var waitingLease = (await queue.ClaimAsync("fairness", TimeSpan.FromSeconds(30), true))!;
    Check(waitingLease.Id == waitingId, "Yield did not allow waiting job to run first");
    Check(await queue.CompleteAsync(waitingLease), "Waiting job completion failed");
    var resumedLease = (await queue.ClaimAsync("fairness", TimeSpan.FromSeconds(30), true))!;
    Check(resumedLease.Id == longId && resumedLease.Attempts == 1, "Yield counted as a failure or lost job");
    Check(await queue.CompleteAsync(resumedLease), "Resumed job completion failed");
    await queue.EnqueueAsync("unsafe-yield", "one", "{}", now);
    var unsafeYield = (await queue.ClaimAsync("unsafe-yield", TimeSpan.FromSeconds(30), false))!;
    Check(!await queue.YieldAsync(unsafeYield), "Unsafe job yielded");
    Check(!await queue.DeferAsync(unsafeYield, TimeSpan.FromMinutes(1)), "Unsafe job deferred");
    var delayedId = await queue.EnqueueAsync("delayed", "one", "{}", now);
    var delayedLease = (await queue.ClaimAsync("delayed", TimeSpan.FromSeconds(30), true))!;
    Check(!await queue.DeferAsync(delayedLease with { Token = Guid.NewGuid() }, TimeSpan.FromMinutes(1)), "Stale job deferred");
    Check(await queue.DeferAsync(delayedLease, TimeSpan.FromMinutes(1)), "Safe job was not deferred");
    Check(await queue.ClaimAsync("delayed", TimeSpan.FromSeconds(30), true) is null, "Deferred job claimed early");
    var delayed = await db.QueuedJobs.AsNoTracking().SingleAsync(x => x.Id == delayedId);
    Check(delayed.Status == QueuedJobStatus.Pending && delayed.Attempts == 0 && delayed.AvailableAt > DateTimeOffset.UtcNow.AddSeconds(40), "Deferred job state invalid");
    var retryId = await queue.EnqueueAsync("retry", "one", "{}", now);
    var retry = (await queue.ClaimAsync("retry", TimeSpan.FromSeconds(30), true))!;
    var forgedId = await queue.EnqueueAsync("retry-limit", "one", "{}", now);
    var forgedLease = (await queue.ClaimAsync("retry-limit", TimeSpan.FromSeconds(30), true))!;
    Check(await queue.FailAsync(forgedLease with { Attempts = 0 }, JobFailure.Retryable, "TRANSIENT", 1), "Retry failure was not recorded");
    var forgedResult = await db.QueuedJobs.AsNoTracking().SingleAsync(x => x.Id == forgedId);
    Check(forgedResult.Status == QueuedJobStatus.DeadLetter && forgedResult.Attempts == 1, "Retry limit trusted the lease instead of persisted attempts");
    Check(await queue.FailAsync(retry, JobFailure.Retryable, "TRANSIENT", 2), "Retry failed");
    var pending = await db.QueuedJobs.AsNoTracking().SingleAsync(x => x.Id == retryId);
    Check(pending.Status == QueuedJobStatus.Pending && pending.AvailableAt > DateTimeOffset.UtcNow, "Backoff not applied");
    await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE [QueuedJobs] SET [AvailableAt]=SYSDATETIMEOFFSET() WHERE [Id]={retryId}");
    retry = (await queue.ClaimAsync("retry", TimeSpan.FromSeconds(30), true))!;
    Check(await queue.FailAsync(retry, JobFailure.Retryable, "TRANSIENT", 2), "Dead-letter transition failed");
    Check((await db.QueuedJobs.AsNoTracking().SingleAsync(x => x.Id == retryId)).Status == QueuedJobStatus.DeadLetter, "Retry limit ignored");
    var loweredId = await queue.EnqueueAsync("lowered-limit", "one", "{}", now);
    var firstAttempt = (await queue.ClaimAsync("lowered-limit", TimeSpan.FromSeconds(30), true, 5))!;
    Check(await queue.FailAsync(firstAttempt, JobFailure.Retryable, "TRANSIENT", 5), "Could not prepare pending retry");
    Check(await queue.ClaimAsync("lowered-limit", TimeSpan.FromSeconds(30), true, 1) is null, "A retry exceeded the lowered attempt limit");
    var lowered = await db.QueuedJobs.AsNoTracking().SingleAsync(x => x.Id == loweredId);
    Check(lowered.Status == QueuedJobStatus.DeadLetter && lowered.Attempts == 1 && lowered.LastErrorCode == "ATTEMPT_LIMIT", "Lowered attempt limit did not dead-letter pending retry");
    var ambiguousId = await queue.EnqueueAsync("unsafe", "one", "{}", now);
    var ambiguous = (await queue.ClaimAsync("unsafe", TimeSpan.FromSeconds(1), false))!;
    await Task.Delay(1500);
    Check(await queue.ClaimAsync("unsafe", TimeSpan.FromSeconds(30), false) is null, "Unsafe expired job was reclaimed");
    Check(!await queue.CompleteAsync(ambiguous), "Expired lease completed job");
    Check((await db.QueuedJobs.AsNoTracking().SingleAsync(x => x.Id == ambiguousId)).Status == QueuedJobStatus.NeedsReview, "Ambiguous job not flagged");
    var reviews = new JobReviews(db);
    try { await reviews.AppendAsync(ambiguousId, "operator", "InvestigationStarted", default); throw new Exception("Review without transaction accepted"); }
    catch (InvalidOperationException ex) when (ex.Message == "Review requires a transaction.") { }
    await using (var transaction = await db.Database.BeginTransactionAsync())
    {
        Check(!await reviews.AppendAsync(id, "operator", "InvestigationStarted", default), "Review accepted for completed job");
        Check(await reviews.AppendAsync(ambiguousId, "operator", "InvestigationStarted", default), "Review not recorded");
        await transaction.RollbackAsync();
    }
    Check((await reviews.ListAsync(ambiguousId, 1, 20, default)).Total == 0, "Review survived rollback");
    await using (var transaction = await db.Database.BeginTransactionAsync())
    {
        Check(await reviews.AppendAsync(ambiguousId, "operator", "AwaitingEvidence", default), "Review insert failed");
        await transaction.CommitAsync();
    }
    var reviewPage = await reviews.ListAsync(ambiguousId, 1, 1, default);
    Check(reviewPage.Total == 1 && reviewPage.Items.Single().Action == "AwaitingEvidence" && reviewPage.Items.Single().StatusAtReview == QueuedJobStatus.NeedsReview, "Review history incorrect");
    Check((await db.QueuedJobs.AsNoTracking().SingleAsync(x => x.Id == ambiguousId)).Status == QueuedJobStatus.NeedsReview, "Review changed queue status");
    // A review must wait for a concurrent status update and re-evaluate the
    // committed status, rather than recording evidence for a stale state.
    await using (var changer = Create())
    await using (var reviewer = Create())
    await using (var statusTransaction = await changer.Database.BeginTransactionAsync())
    await using (var reviewTransaction = await reviewer.Database.BeginTransactionAsync())
    {
        await changer.Database.ExecuteSqlInterpolatedAsync($"UPDATE [QueuedJobs] SET [Status]={(int)QueuedJobStatus.Completed} WHERE [Id]={ambiguousId}");
        var pendingReview = new JobReviews(reviewer).AppendAsync(ambiguousId, "operator", "AwaitingProvider", default);
        if (await Task.WhenAny(pendingReview, Task.Delay(500)) == pendingReview) throw new Exception("Review did not wait for concurrent status update");
        await statusTransaction.CommitAsync();
        Check(!await pendingReview.WaitAsync(TimeSpan.FromSeconds(15)), "Review accepted a stale status");
        await reviewTransaction.CommitAsync();
    }
    Check((await reviews.ListAsync(ambiguousId, 1, 20, default)).Total == 1, "Stale review was persisted");
    await queue.EnqueueAsync("safe", "one", "{}", now);
    var old = (await queue.ClaimAsync("safe", TimeSpan.FromSeconds(1), true))!;
    await Task.Delay(1500);
    Check(await queue.ClaimAsync("safe", TimeSpan.FromSeconds(30), true) is null, "Expired safe job was retried without backoff");
    var delayedRecovery = await db.QueuedJobs.AsNoTracking().SingleAsync(x => x.Id == old.Id);
    Check(delayedRecovery.Status == QueuedJobStatus.Pending && delayedRecovery.AvailableAt > DateTimeOffset.UtcNow && delayedRecovery.LastErrorCode == "LEASE_EXPIRED", "Crash recovery backoff was not recorded");
    await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE [QueuedJobs] SET [AvailableAt]=SYSDATETIMEOFFSET() WHERE [Id]={old.Id}");
    var recovered = await queue.ClaimAsync("safe", TimeSpan.FromSeconds(30), true);
    Check(recovered is not null && recovered.Id == old.Id && recovered.Token != old.Token && recovered.Attempts == 2, "Safe crash recovery failed");
    Check(!await queue.CompleteAsync(old), "Old lease was not fenced");
    Check(await queue.FailAsync(recovered!, JobFailure.UnknownOutcome, "UNKNOWN", 5), "Unknown outcome not handled");
    Check((await db.QueuedJobs.AsNoTracking().SingleAsync(x => x.Id == old.Id)).Status == QueuedJobStatus.NeedsReview, "Unknown outcome retried");
    var crashId = await queue.EnqueueAsync("process-crash", "one", "{}", now);
    var start = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
    start.ArgumentList.Add(System.Reflection.Assembly.GetExecutingAssembly().Location);
    start.ArgumentList.Add("crash-fixture");
    start.ArgumentList.Add(database);
    if (args.Contains("--localdb")) start.ArgumentList.Add("--localdb");
    using (var child = Process.Start(start) ?? throw new Exception("Could not start crash fixture"))
    {
        try
        {
            var line = await child.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(30));
            if (line is null) throw new Exception("Child exited before claiming the crash fixture: " + await child.StandardError.ReadToEndAsync());
            var crashedLease = JsonSerializer.Deserialize<JobLease>(line!) ?? throw new Exception("Invalid child lease");
            Check(crashedLease.Id == crashId, "Child claimed the wrong job");
            child.Kill();
            await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
            await Task.Delay(TimeSpan.FromSeconds(3));
            await using var restartedContext = Create();
            var restartedQueue = new SqlJobQueue(restartedContext);
            Check(await restartedQueue.ClaimAsync("process-crash", TimeSpan.FromSeconds(30), true) is null, "Crash recovery skipped backoff");
            var crashPending = await restartedContext.QueuedJobs.AsNoTracking().SingleAsync(x => x.Id == crashId);
            Check(crashPending.Status == QueuedJobStatus.Pending && crashPending.LastErrorCode == "LEASE_EXPIRED" && crashPending.AvailableAt > DateTimeOffset.UtcNow, "Crashed process lease was not recovered with backoff");
            await restartedContext.Database.ExecuteSqlInterpolatedAsync($"UPDATE [QueuedJobs] SET [AvailableAt]=SYSDATETIMEOFFSET() WHERE [Id]={crashId}");
            var restartedLease = await restartedQueue.ClaimAsync("process-crash", TimeSpan.FromSeconds(30), true);
            Check(restartedLease is not null && restartedLease.Id == crashId && restartedLease.Token != crashedLease.Token && restartedLease.Attempts == 2, "Restarted worker could not reclaim the job");
            Check(!await restartedQueue.CompleteAsync(crashedLease), "Crashed worker lease completed the recovered job");
            Check(await restartedQueue.CompleteAsync(restartedLease!), "Restarted worker could not complete the job");
        }
        finally { if (!child.HasExited) { child.Kill(); await child.WaitForExitAsync(); } }
    }
    var expiredLimitId = await queue.EnqueueAsync("safe-limit", "one", "{}", now);
    Check(await queue.ClaimAsync("safe-limit", TimeSpan.FromSeconds(1), true, 1) is not null, "Could not prepare expiring limit fixture");
    await Task.Delay(1500);
    Check(await queue.ClaimAsync("safe-limit", TimeSpan.FromSeconds(30), true, 1) is null, "Expired job exceeded attempt limit");
    Check((await db.QueuedJobs.AsNoTracking().SingleAsync(x => x.Id == expiredLimitId)).Status == QueuedJobStatus.DeadLetter, "Expired job at attempt limit did not dead-letter");
    foreach (var (kind, claimedSafe, currentSafe) in new[] { ("policy-to-safe", false, true), ("policy-to-unsafe", true, false) })
    {
        var policyId = await queue.EnqueueAsync(kind, "one", "{}", now);
        var policyLease = await queue.ClaimAsync(kind, TimeSpan.FromSeconds(30), claimedSafe);
        Check(policyLease is not null, "Could not claim policy-change fixture");
        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE [QueuedJobs] SET [LeaseExpiresAt]=DATEADD(second,-1,SYSDATETIMEOFFSET()) WHERE [Id]={policyId}");
        Check(await queue.ClaimAsync(kind, TimeSpan.FromSeconds(30), currentSafe) is null, "Policy change automatically retried an uncertain job");
        var policyResult = await db.QueuedJobs.AsNoTracking().SingleAsync(x => x.Id == policyId);
        Check(policyResult.Status == QueuedJobStatus.NeedsReview && !policyResult.LeaseSafeToRetry, "Policy change was not conservatively reviewed");
    }
    Console.WriteLine("Queue checks passed: deduplication, concurrent claim, lease fencing, renewal, backoff, dead letter, crash recovery and unknown outcome.");
}
finally { await db.Database.EnsureDeletedAsync(); }

// Exercise the actual migration, including refusing invalid pre-existing rows
// and transactional rollback if the former collation cannot represent data.
await using var migrationDb = Create();
try
{
    // Scope the rollback to this queue migration. Subsequent price history is intentionally irreversible.
    var migrator = migrationDb.GetService<IMigrator>();
    await migrator.MigrateAsync("20261129114233_AddCampaignReviewSnapshot");
    var legacyId = Guid.NewGuid();
    await migrationDb.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO [QueuedJobs] ([Id],[Kind],[IdempotencyKey],[Payload],[Status],[Attempts],[AvailableAt],[CreatedAt],[LeaseSafeToRetry]) VALUES ({legacyId},{"bad "},{"legacy"},{"{}"},0,0,SYSDATETIMEOFFSET(),SYSDATETIMEOFFSET(),0)");
    try { await migrator.MigrateAsync("20261129124040_EnforceQueueKindIdentity"); throw new Exception("Migration accepted invalid legacy kind"); }
    catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number == 51000) { }
    Check((await migrationDb.QueuedJobs.AsNoTracking().SingleAsync(x => x.Id == legacyId)).Kind == "bad ", "Failed migration modified legacy data");
    await migrationDb.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM [QueuedJobs] WHERE [Id]={legacyId}");
    await migrator.MigrateAsync("20261129124040_EnforceQueueKindIdentity");
    var queue = new SqlJobQueue(migrationDb);
    var first = await queue.EnqueueAsync("Case", "one", "{}", DateTimeOffset.UtcNow);
    var second = await queue.EnqueueAsync("case", "one", "{}", DateTimeOffset.UtcNow);
    try { await migrator.MigrateAsync("20261129114233_AddCampaignReviewSnapshot"); throw new Exception("Rollback accepted colliding kinds"); }
    catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number is 1505 or 2601 or 2627) { }
    Check(await migrationDb.QueuedJobs.AsNoTracking().CountAsync(x => x.Id == first || x.Id == second) == 2, "Failed rollback changed queue data");
    Console.WriteLine("Migration checks passed: invalid legacy row retained and conflicting rollback rolled back.");
}
finally { await migrationDb.Database.EnsureDeletedAsync(); }
