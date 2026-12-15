using System.Data;
using Infrastrcuture;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

var connection = Environment.GetEnvironmentVariable("ELLAM_ISOLATION_TEST_CONNECTION")
    ?? throw new InvalidOperationException("Set ELLAM_ISOLATION_TEST_CONNECTION to a disposable or development SQL Server database.");
// Give this test a dedicated, one-connection pool without disturbing the API's pool.
var connectionBuilder = new SqlConnectionStringBuilder(connection)
{
    Pooling = true,
    MinPoolSize = 0,
    MaxPoolSize = 1,
    ApplicationName = $"EllamIsolationChecks-{Guid.NewGuid():N}"
};
var options = new DbContextOptionsBuilder<EllamDbContext>().UseSqlServer(connectionBuilder.ConnectionString)
    .AddInterceptors(new ReadCommittedConnectionInterceptor()).Options;

static async Task<(int session, int isolation)> ReadSession(EllamDbContext db)
{
    await using var cmd = db.Database.GetDbConnection().CreateCommand();
    cmd.Transaction = db.Database.CurrentTransaction?.GetDbTransaction();
    cmd.CommandText = "SELECT @@SPID, transaction_isolation_level FROM sys.dm_exec_sessions WHERE session_id = @@SPID";
    await using var reader = await cmd.ExecuteReaderAsync();
    await reader.ReadAsync();
    return (reader.GetInt16(0), reader.GetInt16(1));
}

// Pool size one ensures the subsequent checkout reuses the same physical SPID.
int session;
await using (var first = new EllamDbContext(options))
{
    await first.Database.OpenConnectionAsync();
    await using var tx = await first.Database.BeginTransactionAsync(IsolationLevel.Serializable);
    var actual = await ReadSession(first);
    if (actual.isolation != 4) throw new Exception("Explicit SERIALIZABLE transaction was not preserved.");
    session = actual.session;
    await tx.RollbackAsync();
}
await using (var second = new EllamDbContext(options))
{
    await second.Database.OpenConnectionAsync();
    var actual = await ReadSession(second);
    if (actual.session != session || actual.isolation != 2) throw new Exception($"Pooled connection: expected session {session} at READ COMMITTED; got {actual}.");
    await using var tx = await second.Database.BeginTransactionAsync(IsolationLevel.Serializable);
    if ((await ReadSession(second)).isolation != 4) throw new Exception("Explicit isolation changed on reused connection.");
    await tx.RollbackAsync();
}
Console.WriteLine("PASS: reused SQL connection restored READ COMMITTED and explicit SERIALIZABLE transactions remained intact.");
