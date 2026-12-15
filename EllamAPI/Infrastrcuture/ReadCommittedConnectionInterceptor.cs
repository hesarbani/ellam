using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Infrastrcuture;

// SQL Server can retain the isolation level of a previous transaction when a
// pooled connection is reused. Restore the application default on checkout;
// explicit transactions set their own level after the connection is opened.
public sealed class ReadCommittedConnectionInterceptor : DbConnectionInterceptor
{
    public override void ConnectionOpened(DbConnection connection, ConnectionEndEventData eventData)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SET TRANSACTION ISOLATION LEVEL READ COMMITTED";
        command.ExecuteNonQuery();
    }

    public override async Task ConnectionOpenedAsync(DbConnection connection, ConnectionEndEventData eventData, CancellationToken cancellationToken = default)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "SET TRANSACTION ISOLATION LEVEL READ COMMITTED";
        await command.ExecuteNonQueryAsync(cancellationToken);
    }
}
