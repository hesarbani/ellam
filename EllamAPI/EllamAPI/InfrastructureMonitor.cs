using Domain;
using EllamAPI.BackgroundJobs;
using Infrastrcuture;
using Microsoft.EntityFrameworkCore;
using System.Collections.Concurrent;
using System.Diagnostics;

namespace EllamAPI;

// The only labels accepted here are static handler registrations. Never derive
// labels from a URL, a user, an exception message or a job's contents.
public sealed class InfrastructureMonitor(IEnumerable<JobHandlerRegistration> registrations,
    IServiceScopeFactory scopes, ILogger<InfrastructureMonitor> log) : BackgroundService
{
    readonly DateTimeOffset started = DateTimeOffset.UtcNow;
    readonly ConcurrentDictionary<string,DateTimeOffset> pulses = new();
    readonly JobHandlerRegistration[] handlers = registrations.ToArray();
    long requests, failed, rejected, throttled, slow, elapsed, recentErrors;
    public void Pulse(string kind) => pulses[kind] = DateTimeOffset.UtcNow;

    public void Observe(int code, TimeSpan duration)
    {
        Interlocked.Increment(ref requests);
        Interlocked.Add(ref elapsed,(long)duration.TotalMilliseconds);
        if (duration.TotalSeconds >= 3) Interlocked.Increment(ref slow);
        if (code == 429) Interlocked.Increment(ref throttled);
        if (code is 401 or 403) Interlocked.Increment(ref rejected);
        if (code >= 500)
        {
            Interlocked.Increment(ref failed);
            Interlocked.Increment(ref recentErrors);
        }
    }

    private sealed record QueueState(int Overdue,int Expired,int Review,int Dead);
    private sealed record WorkerState(string Kind,DateTimeOffset? LastSeen,bool Stale);
    private WorkerState[] Workers(DateTimeOffset now) => handlers.Select(h => {
        var seen = pulses.TryGetValue(h.Kind,out var last) ? last : (DateTimeOffset?)null;
        return new WorkerState(h.Kind,seen,now-(seen??started)>TimeSpan.FromSeconds(Math.Max(60,h.LeaseSeconds)));
    }).ToArray();

    private static async Task<QueueState> Queue(EllamDbContext db,CancellationToken ct)
    {
        return await db.Database.SqlQuery<QueueState>($"""
            SELECT COUNT(CASE WHEN Status={(int)QueuedJobStatus.Pending} AND AvailableAt<DATEADD(minute,-5,SYSDATETIMEOFFSET()) THEN 1 END) Overdue,
                   COUNT(CASE WHEN Status={(int)QueuedJobStatus.Leased} AND LeaseExpiresAt<SYSDATETIMEOFFSET() THEN 1 END) Expired,
                   COUNT(CASE WHEN Status={(int)QueuedJobStatus.NeedsReview} THEN 1 END) Review,
                   COUNT(CASE WHEN Status={(int)QueuedJobStatus.DeadLetter} THEN 1 END) Dead
              FROM dbo.QueuedJobs WHERE Status IN ({(int)QueuedJobStatus.Pending},{(int)QueuedJobStatus.Leased},
                                                  {(int)QueuedJobStatus.NeedsReview},{(int)QueuedJobStatus.DeadLetter})
            """).SingleAsync(ct);
    }

    private static string[] Alerts(QueueState q,WorkerState[] workers,long errors)
    {
        List<string> alerts = [];
        if (q.Overdue>0) alerts.Add("QUEUE_DELAY");
        if (q.Expired>0) alerts.Add("EXPIRED_LEASE");
        if (q.Review>0) alerts.Add("REVIEW_REQUIRED");
        if (q.Dead>0) alerts.Add("DEAD_LETTER");
        if (workers.Any(w=>w.Stale)) alerts.Add("WORKER_STALE");
        if (errors>=5) alerts.Add("HTTP_ERRORS");
        return alerts.ToArray();
    }

    public async Task<IResult> Snapshot(EllamDbContext db,CancellationToken ct)
    {
        var queue=await Queue(db,ct);
        var now=DateTimeOffset.UtcNow;
        var workers=Workers(now);
        var total=Interlocked.Read(ref requests);
        return Results.Ok(new {started,now,workers,queue,alerts=Alerts(queue,workers,Interlocked.Read(ref recentErrors)),
            http=new {total,failed=Interlocked.Read(ref failed),rejected=Interlocked.Read(ref rejected),
                throttled=Interlocked.Read(ref throttled),slow=Interlocked.Read(ref slow),
                meanMs=total==0?0:Interlocked.Read(ref elapsed)/total}});
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        string previous="";
        while(await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await using var scope=scopes.CreateAsyncScope();
                using var timeout=CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(10));
                var db=scope.ServiceProvider.GetRequiredService<EllamDbContext>();
                var state=await Queue(db,timeout.Token);
                await db.Database.ExecuteSqlRawAsync("DELETE TOP (10000) FROM dbo.LoginLimits WHERE ResetAt<SYSDATETIMEOFFSET()", timeout.Token);
                var codes=string.Join(",",Alerts(state,Workers(DateTimeOffset.UtcNow),Interlocked.Exchange(ref recentErrors,0)));
                if(codes!=previous)
                {
                    if(codes.Length==0) log.LogInformation("Infrastructure alerts cleared");
                    else log.LogWarning("Infrastructure alerts {Codes} overdue={Overdue} expired={Expired} review={Review} dead={Dead}",
                        codes,state.Overdue,state.Expired,state.Review,state.Dead);
                    previous=codes;
                }
            }
            catch(OperationCanceledException) when(stoppingToken.IsCancellationRequested) { break; }
            catch(Exception)
            {
                if(previous!="QUEUE_UNAVAILABLE") log.LogError("Infrastructure alerts QUEUE_UNAVAILABLE");
                previous="QUEUE_UNAVAILABLE";
            }
        }
    }

    public static void Install(WebApplication app)
    {
        var monitor=app.Services.GetRequiredService<InfrastructureMonitor>();
        app.MapGet("/api/v1/operations/metrics",(EllamDbContext db,CancellationToken ct)=>monitor.Snapshot(db,ct))
            .RequireAuthorization(p=>p.RequireRole(AppRoles.Owner,AppRoles.Admin,AppRoles.Technical));
        app.Use(async (context,next)=>{
            var start=Stopwatch.GetTimestamp();
            var response=context.Response;
            var api=context.Request.Path.StartsWithSegments("/api");
            response.OnStarting(()=>{
                var h=response.Headers;
                if(api || context.Request.Path.StartsWithSegments("/health")) h.CacheControl="no-store";
                h["X-Content-Type-Options"]="nosniff";
                h["X-Frame-Options"]="DENY";
                h["Referrer-Policy"]="no-referrer";
                if(api) h.ContentSecurityPolicy="default-src 'none'; frame-ancestors 'none'; base-uri 'none'";
                if(context.Request.IsHttps && !app.Environment.IsDevelopment()) h.StrictTransportSecurity="max-age=31536000";
                return Task.CompletedTask;
            });
            try { await next(); }
            catch(OperationCanceledException) when(context.RequestAborted.IsCancellationRequested) { response.HttpContext.Abort(); }
            catch(Exception ex)
            {
                var code=ex switch {
                    BadHttpRequestException bad => bad.StatusCode,
                    DbUpdateConcurrencyException => 409,
                    _ => 500
                };
                if(code>=500) monitor.Unexpected(ex.GetType().Name);
                if(response.HasStarted) {context.Abort();return;}
                response.Clear();
                response.StatusCode=code;
                await response.WriteAsJsonAsync(new {error=code switch {
                    413=>"حجم درخواست بیش از حد مجاز است.",
                    409=>"اطلاعات هم‌زمان تغییر کرده است. صفحه را تازه کنید.",
                    >=500=>"خطای داخلی سرویس. دوباره تلاش کنید.",
                    _=>"درخواست معتبر نیست."
                }});
            }
            finally { monitor.Observe(response.StatusCode,Stopwatch.GetElapsedTime(start)); }
        });
    }

    void Unexpected(string type) => log.LogError("Request failed {ExceptionType}",type);
}
