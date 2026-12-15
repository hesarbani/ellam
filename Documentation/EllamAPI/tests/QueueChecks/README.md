# SQL queue checks

Run from the EllamAPI repository root:

```powershell
dotnet run --project tests/QueueChecks/QueueChecks.csproj
```

The checks connect to the default local SQL Server instance using Windows authentication, create an isolated database named `EllamQueueTest_<guid>`, and delete that database on exit. The caller needs database creation and deletion permissions. They do not send messages or contact an external provider.

The recovery check starts a separate local test process, waits until it has claimed a retry-safe job, and terminates that process. A new queue instance then verifies lease expiration, recovery backoff, a fresh fencing token, and rejection of the terminated process's old token. This checks process death and SQL persistence; it does not simulate a machine reboot or verify external delivery behavior.

## Integration contract

Register `IJobQueue` as scoped to `SqlJobQueue`; never share an EF DbContext between concurrent workers. The kind and idempotency key identify one immutable job. Re-enqueue with the same payload returns the existing ID and preserves its original schedule; a different payload is rejected. Handler registration must ensure that every worker for a particular kind uses the same lease recovery policy and attempt limit.

A lease is fenced by a unique token and database time. Renew, complete and fail require a current unexpired lease. For a handler whose side effects are truly idempotent, an expired lease may be retried until the attempt limit; otherwise an expired lease moves to NeedsReview. A failure with unknown external outcome also moves to NeedsReview, never automatically retries. Retryable failures use capped exponential backoff and permanent or exhausted failures enter DeadLetter.

Database fencing alone cannot prevent a previously started external call from succeeding after its lease expires. Sending requires a provider-supported idempotency key or explicit reconciliation, and consent and authorization checks at the point of sending. The generic background worker has no registered handlers by default; it does not provide delivery, a scheduling policy, operational resolution of uncertain outcomes or external exactly-once guarantees. A read-only, paginated monitoring UI and API exist for authorized roles.

The worker checks use an in-memory queue fake and do not need SQL Server:

```powershell
dotnet run --project tests/WorkerChecks/WorkerChecks.csproj
```

The worker creates a scope for each claimed job and a separate scope for lease renewal. It cancels a handler if lease renewal fails and never records its result after a lost lease or shutdown. A handler that ignores cancellation can still finish an external call; this must be addressed by idempotent providers or reconciliation.
