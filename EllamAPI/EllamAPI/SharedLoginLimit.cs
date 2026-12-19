using Infrastrcuture;
using Microsoft.EntityFrameworkCore;
using System.Security.Cryptography;
using System.Text;

namespace EllamAPI;

public static class SharedLoginLimit
{
    // One atomic statement, independent of the authentication transaction. Use
    // SQL time so instances with differing clocks cannot extend the window.
    public static async Task<bool> Admit(EllamDbContext db, HttpContext context, string jwtKey)
    {
        var address=context.Connection.RemoteIpAddress;
        if(address?.IsIPv4MappedToIPv6==true) address=address.MapToIPv4();
        var key=HMACSHA256.HashData(Encoding.UTF8.GetBytes(jwtKey),Encoding.UTF8.GetBytes("login-limit/v1/"+address));
        var ct=context.RequestAborted;
        var rows=await db.Database.SqlQuery<int>($"""
            DECLARE @now datetimeoffset = SYSDATETIMEOFFSET();
            MERGE dbo.LoginLimits WITH (HOLDLOCK) AS target
            USING (SELECT {key} AS PeerHash) AS source
            ON target.PeerHash=source.PeerHash
            WHEN NOT MATCHED THEN INSERT(PeerHash,ResetAt,Attempts)
                VALUES(source.PeerHash,DATEADD(minute,1,@now),1)
            WHEN MATCHED AND (target.ResetAt<=@now OR target.Attempts<10) THEN
                UPDATE SET ResetAt=CASE WHEN target.ResetAt<=@now THEN DATEADD(minute,1,@now) ELSE target.ResetAt END,
                           Attempts=CASE WHEN target.ResetAt<=@now THEN 1 ELSE target.Attempts+1 END
            OUTPUT CAST(inserted.Attempts AS int) AS [Value];
            """).ToListAsync(ct);
        return rows.Count==1;
    }
}
