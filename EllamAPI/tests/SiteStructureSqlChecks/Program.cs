using System.Net;
using System.Text.Json;
using Application;
using Domain;
using EllamAPI;
using EllamAPI.BackgroundJobs;
using Infrastrcuture;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

// SQL Server and the application can observe different clock ticks immediately after enqueue.
static async Task<JobLease?> ClaimReady(SqlJobQueue queue, string kind, TimeSpan duration, bool safe)
{
    for (var attempt = 0; attempt < 20; attempt++)
    {
        if (await queue.ClaimAsync(kind, duration, safe) is { } lease) return lease;
        await Task.Delay(25);
    }
    return null;
}
var server = args.Contains("--localdb") ? @"(localdb)\MSSQLLocalDB" : "localhost";
var name = "EllamStructureTest_" + Guid.NewGuid().ToString("N");
var dir = Path.Combine(Path.GetTempPath(), name);
var options = new DbContextOptionsBuilder<EllamDbContext>().UseSqlServer($"Server={server};Database={name};Trusted_Connection=True;TrustServerCertificate=True").Options;
await using var db = new EllamDbContext(options);
try {
 await db.Database.MigrateAsync();
 var source = new DiscoverySource { Name="Fixture", BaseUrl="https://example.com/", Status=SourceReviewStatus.Approved };
 db.DiscoverySources.Add(source); db.Add(new SiteStructurePolicy { SourceId=source.Id, Enabled=true, Provider="Ollama", Model="fixture" }); await db.SaveChangesAsync();
 var crawlRun=new CrawlRun { SourceId=source.Id }; db.CrawlRuns.Add(crawlRun); await db.SaveChangesAsync();
 for (var i=0;i<30;i++) db.IndexedSourcePages.Add(new IndexedSourcePage { SourceId=source.Id, LastRunId=crawlRun.Id, Url=$"https://example.com/profile/{i}", UrlHash=CrawlHandler.Hash($"https://example.com/profile/{i}"), HttpStatus=200, PageType="BusinessDetail", LastObservedAt=DateTimeOffset.UtcNow });
 await db.SaveChangesAsync();
 var settings = new AiSettingsStore(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?> { ["AiSettings:Directory"]=dir }).Build());
 await settings.SaveAsync(new AiSettingsInput("Ollama","fixture",null,"127.0.0.1",11434), default);
 var ids = new List<Guid>();
 for (var i=0;i<6;i++) { await using var tx=await db.Database.BeginTransactionAsync(); var id=await SiteStructureEnqueue.TryEnqueueAsync(db,Guid.NewGuid(),source,$"https://example.com/profile/{i}",default); await tx.CommitAsync(); if(id.HasValue) ids.Add(id.Value); }
 if(ids.Count!=6) throw new Exception("Combined analysis did not enqueue");
 var duplicate=await SiteStructureEnqueue.TryEnqueueAsync(db,Guid.NewGuid(),source,"https://example.com/profile/0",default);
 if(duplicate!=ids[0]) throw new Exception("Idempotency failed");
 var queue=new SqlJobQueue(db); var lease=await ClaimReady(queue, SiteStructureHandler.Kind,TimeSpan.FromMinutes(2),true) ?? throw new Exception("No job claimed");
 var fake=new FakeHandler(); var preview=new FakePreview(); var handler=new SiteStructureHandler(db,preview,settings,new WebsiteStructureAiAnalyzer(fake));
 var result=await handler.HandleAsync(lease,default);
 if(preview.Calls!=30 || fake.SampleCount!=27) throw new Exception("Expected 27 training pages and three independent holdout pages");
 if(ids.Distinct().Count()!=1) throw new Exception("Expected one combined batch job per policy revision.");
 if(result.Failure is not null) throw new Exception("Unexpected failure: "+result.Failure);
 if(await db.Set<SiteStructureProposal>().CountAsync()!=1 || await db.Set<WebsiteProfileVersion>().CountAsync(x=>!x.IsActive)!=1) throw new Exception("Inactive proposal not saved");
 if(fake.Calls!=1) throw new Exception("Model not invoked");
 await queue.CompleteAsync(lease);
 var changed=await db.Set<SiteStructurePolicy>().SingleAsync(); changed.Revision++; await db.SaveChangesAsync();
 await using (var tx=await db.Database.BeginTransactionAsync()) { await SiteStructureEnqueue.TryEnqueueAsync(db,Guid.NewGuid(),source,"https://example.com/profile/0",default); await tx.CommitAsync(); }
 var next=await ClaimReady(queue, SiteStructureHandler.Kind,TimeSpan.FromMinutes(2),true) ?? throw new Exception("No second job");
 fake.Callback=async () => { await using var other=new EllamDbContext(options); var policy=await other.Set<SiteStructurePolicy>().SingleAsync(); policy.Enabled=false; policy.Revision++; await other.SaveChangesAsync(); };
 await handler.HandleAsync(next,default);
 if(await db.Set<SiteStructureProposal>().CountAsync()!=1) throw new Exception("Revoked policy saved proposal");
 await using (var other=new EllamDbContext(options)) { var policy=await other.Set<SiteStructurePolicy>().SingleAsync(); policy.Enabled=true; policy.Revision--; await other.SaveChangesAsync(); }
 fake.Callback=async () => { await using var other=new EllamDbContext(options); var row=await other.QueuedJobs.SingleAsync(x=>x.Id==next.Id); row.LeaseExpiresAt=DateTimeOffset.UtcNow.AddMinutes(-1); await other.SaveChangesAsync(); };
 await handler.HandleAsync(next,default);
 if(await db.Set<SiteStructureProposal>().CountAsync()!=1) throw new Exception("Expired lease saved proposal");
 await using (var other=new EllamDbContext(options)) { var expired=await other.QueuedJobs.SingleAsync(x=>x.Id==next.Id); expired.Status=QueuedJobStatus.DeadLetter; await other.SaveChangesAsync(); }
 db.ChangeTracker.Clear(); changed=await db.Set<SiteStructurePolicy>().SingleAsync(); changed.Revision++; await db.SaveChangesAsync();
 await using (var tx=await db.Database.BeginTransactionAsync()) { await SiteStructureEnqueue.TryEnqueueAsync(db,Guid.NewGuid(),source,"https://example.com/profile/0",default); await tx.CommitAsync(); }
 var valid=await ClaimReady(queue, SiteStructureHandler.Kind,TimeSpan.FromMinutes(2),true) ?? throw new Exception("No validation job");
 fake.Callback=null;
 foreach (var status in new[] { 429, 403 }) {
   preview.ErrorStatus=status; var beforeCalls=preview.Calls; var beforeModel=fake.Calls;
   var blocked=await handler.HandleAsync(valid,default);
   if(blocked.ErrorCode!=$"SOURCE_HTTP_{status}" || blocked.Failure!=JobFailure.Permanent || preview.Calls!=beforeCalls+1 || fake.Calls!=beforeModel) throw new Exception("Source access status not honored immediately");
 }
 preview.ErrorStatus=null;
 fake.Callback=null; fake.IncludePhone=true; preview.Good=true;
 var approved=await handler.HandleAsync(valid,default);
 if(approved.Failure is not null || await db.Set<WebsiteProfileVersion>().CountAsync(x=>x.IsActive && x.ApprovedBy=="system:site-structure-validation")!=1) throw new Exception("Evidence-based activation failed");
 await queue.CompleteAsync(valid);
 db.ChangeTracker.Clear(); changed=await db.Set<SiteStructurePolicy>().SingleAsync(); changed.Revision++; await db.SaveChangesAsync();
 for(var i=0;i<5;i++) db.IndexedSourcePages.Add(new IndexedSourcePage { SourceId=source.Id, LastRunId=crawlRun.Id, Url=$"https://example.com/listing/{i}", UrlHash=CrawlHandler.Hash($"https://example.com/listing/{i}"), HttpStatus=200, PageType="Listing", LastObservedAt=DateTimeOffset.UtcNow.AddMinutes(2) });
 await db.SaveChangesAsync();
 await using (var tx=await db.Database.BeginTransactionAsync()) { await SiteStructureEnqueue.TryEnqueueAsync(db,Guid.NewGuid(),source,"https://example.com/profile/0",default,force:true); await tx.CommitAsync(); }
 var mixed=await ClaimReady(queue, SiteStructureHandler.Kind,TimeSpan.FromMinutes(2),true) ?? throw new Exception("No mixed-scope job");
 preview.Mixed=true;
 var mixedResult=await handler.HandleAsync(mixed,default);
 if(mixedResult.Failure is not null || fake.SampleCount!=27) throw new Exception("Physician details were not preferred or unrelated listing samples reached the provider.");
 await queue.CompleteAsync(mixed);
 var listing=await ClaimReady(queue, SiteStructureHandler.Kind,TimeSpan.FromMinutes(2),true) ?? throw new Exception("Separate listing analysis was not queued.");
 preview.VerifyDestinations=true;
 var listingResult=await handler.HandleAsync(listing,default);
 if(listingResult.Failure is not null || fake.SampleCount!=2) throw new Exception("Listing training/holdout separation failed.");
 var listingProposal=await db.Set<SiteStructureProposal>().AsNoTracking().SingleAsync(x=>x.JobId==listing.Id);
 if(listingProposal.PageType!="Listing" || listingProposal.ValidationCode!="VALIDATED" || !await db.Set<WebsiteProfileVersion>().AnyAsync(x=>x.Id==listingProposal.ProfileId && x.IsActive)) throw new Exception("Independently validated listing profile was not activated.");
 if(preview.DestinationCalls!=3) throw new Exception("Listing destinations were not independently fetched.");
 await queue.CompleteAsync(listing);
 // A proposed card that leads to a page the independent extractor does not
 // recognize as a business must never activate the new listing version.
 db.ChangeTracker.Clear(); changed=await db.Set<SiteStructurePolicy>().SingleAsync(); changed.Revision++; await db.SaveChangesAsync();
 await using (var tx=await db.Database.BeginTransactionAsync()) { await SiteStructureEnqueue.TryEnqueueAsync(db,Guid.NewGuid(),source,"https://example.com/profile/0",default,force:true); await tx.CommitAsync(); }
 var newDetail=await ClaimReady(queue, SiteStructureHandler.Kind,TimeSpan.FromMinutes(2),true) ?? throw new Exception("Missing detail job");
 await queue.CompleteAsync(newDetail);
 var rejectedListing=await ClaimReady(queue, SiteStructureHandler.Kind,TimeSpan.FromMinutes(2),true) ?? throw new Exception("Missing listing rejection job");
 preview.RejectDestination=true; preview.DestinationCalls=0;
 var rejectedResult=await handler.HandleAsync(rejectedListing,default);
 if(rejectedResult.Failure is not null) throw new Exception("Rejection analysis failed unexpectedly.");
 var rejectedProposal=await db.Set<SiteStructureProposal>().AsNoTracking().SingleAsync(x=>x.JobId==rejectedListing.Id);
 if(rejectedProposal.ValidationCode!="PAGE_TYPE_UNVERIFIABLE" || await db.Set<WebsiteProfileVersion>().AnyAsync(x=>x.Id==rejectedProposal.ProfileId && x.IsActive)) throw new Exception("Unverified destination activated a listing profile.");
 await queue.CompleteAsync(rejectedListing); preview.RejectDestination=false;
 // A directory profile written before typed scope keys must survive activation
 // of a validated business profile under the same prefix.
 var legacySource=new DiscoverySource { Name="Legacy scope fixture", BaseUrl="https://legacy.example/", Status=SourceReviewStatus.Approved };
 db.DiscoverySources.Add(legacySource); db.Set<SiteStructurePolicy>().Add(new SiteStructurePolicy { SourceId=legacySource.Id, Enabled=true, Provider="Ollama", Model="fixture" });
 var legacyRun=new CrawlRun { SourceId=legacySource.Id, SourceRevision=legacySource.Revision }; db.CrawlRuns.Add(legacyRun);
 var oldRules="""{"schemaVersion":1,"pageTypes":[{"name":"Listing","urlPrefix":"/profile"}],"fields":[{"name":"detail_link","method":"css","selector":"a.card"}]}""";
 var detailKey=WebsiteProfileScope.Key("""{"schemaVersion":1,"pageTypes":[{"name":"BusinessDetail","urlPrefix":"/profile"}],"fields":[{"name":"name","method":"jsonld","selector":"$.name"}]}""");
 var oldProfile=new WebsiteProfileVersion { SourceId=legacySource.Id, SourceRevision=legacySource.Revision, Version=1, IsActive=true, ApprovedAt=DateTimeOffset.UtcNow, ApprovedBy="test", ScopeKey=detailKey, RulesJson=oldRules };
 db.WebsiteProfileVersions.Add(oldProfile);
 for(var i=0;i<15;i++) { var u=$"https://legacy.example/profile/{i}"; db.IndexedSourcePages.Add(new IndexedSourcePage { SourceId=legacySource.Id, LastRunId=legacyRun.Id, Url=u, UrlHash=CrawlHandler.Hash(u), HttpStatus=200, PageType="BusinessDetail", LastObservedAt=DateTimeOffset.UtcNow }); }
 await db.SaveChangesAsync();
 await using (var tx=await db.Database.BeginTransactionAsync()) { await SiteStructureEnqueue.TryEnqueueAsync(db,legacyRun.Id,legacySource,"https://legacy.example/profile/0",default,force:true); await tx.CommitAsync(); }
 var legacyLease=await ClaimReady(queue, SiteStructureHandler.Kind,TimeSpan.FromMinutes(2),true) ?? throw new Exception("Legacy migration fixture missing");
 var legacyResult=await handler.HandleAsync(legacyLease,default);
 if(legacyResult.Failure is not null) throw new Exception("Legacy scope activation failed: "+legacyResult.ErrorCode);
 db.ChangeTracker.Clear();
 var activeLegacy=await db.WebsiteProfileVersions.AsNoTracking().Where(x=>x.SourceId==legacySource.Id && x.IsActive).ToListAsync();
 if(activeLegacy.Count!=2 || activeLegacy.Select(x=>x.ScopeKey).Distinct().Count()!=2 || !activeLegacy.Any(x=>x.Id==oldProfile.Id && x.ScopeKey==WebsiteProfileScope.Key(oldRules))) throw new Exception("Legacy active scope was not preserved and migrated.");
 await queue.CompleteAsync(legacyLease);
 var unknownSource=new DiscoverySource { Name="Unknown type fixture", BaseUrl="https://unknown.example/", Status=SourceReviewStatus.Approved };
 db.DiscoverySources.Add(unknownSource); db.Set<SiteStructurePolicy>().Add(new SiteStructurePolicy { SourceId=unknownSource.Id, Enabled=true, Provider="Ollama", Model="fixture" });
 var unknownRun=new CrawlRun { SourceId=unknownSource.Id, SourceRevision=unknownSource.Revision }; db.CrawlRuns.Add(unknownRun);
 for(var i=0;i<5;i++) { var u=$"https://unknown.example/unknown/{i}"; db.IndexedSourcePages.Add(new IndexedSourcePage { SourceId=unknownSource.Id, LastRunId=unknownRun.Id, Url=u, UrlHash=CrawlHandler.Hash(u), HttpStatus=200, PageType=null, LastObservedAt=DateTimeOffset.UtcNow }); }
 // Other page types are unnecessary; the source still needs the minimum batch threshold.
 for(var i=0;i<10;i++) { var u=$"https://unknown.example/other{i}"; db.IndexedSourcePages.Add(new IndexedSourcePage { SourceId=unknownSource.Id, LastRunId=unknownRun.Id, Url=u, UrlHash=CrawlHandler.Hash(u), HttpStatus=200, PageType=null, LastObservedAt=DateTimeOffset.UtcNow }); }
 await db.SaveChangesAsync();
 await using (var tx=await db.Database.BeginTransactionAsync()) { await SiteStructureEnqueue.TryEnqueueAsync(db,unknownRun.Id,unknownSource,"https://unknown.example/unknown/0",default,force:true); await tx.CommitAsync(); }
 var unknownLease=await ClaimReady(queue, SiteStructureHandler.Kind,TimeSpan.FromMinutes(2),true) ?? throw new Exception("Unknown fixture missing");
 var unknownResult=await handler.HandleAsync(unknownLease,default);
 if(unknownResult.Failure is not null) throw new Exception("Unknown type analysis failed: "+unknownResult.ErrorCode);
 var classified=await db.Set<SiteStructureProposal>().AsNoTracking().SingleAsync(x=>x.JobId==unknownLease.Id);
 if(classified.PageType!="Listing" || classified.ValidationCode!="VALIDATED" || !await db.WebsiteProfileVersions.AnyAsync(x=>x.Id==classified.ProfileId && x.IsActive)) throw new Exception("Unknown type was not independently classified and validated.");
 Console.WriteLine("SiteStructure SQL checks passed: migration, bounded enqueue, deduplication, inactive proposal, in-flight consent revocation and expired lease fencing.");
} finally { await db.Database.EnsureDeletedAsync(); if(Directory.Exists(dir)) Directory.Delete(dir,true); }
sealed class FakePreview:IDiscoveryPreview, IStoredPages
{
    public async Task<StoredPage> Read(Guid sourceId, string url, CancellationToken ct) =>
        new(await Fetch(url, new Uri(url).Host, ct), DateTimeOffset.UtcNow);
    public Task<StructurePreviewObservation> Structure(Guid sourceId, string url, CancellationToken ct) =>
        FetchForStructure(url, new Uri(url).Host, ct);
    public Task<PreviewObservation> Profile(Guid sourceId, string url, bool allLinks, string rules, CancellationToken ct) =>
        ((IDiscoveryPreview)this).FetchForProfile(url, new Uri(url).Host, allLinks, rules, ct);
 public int Calls; public int DestinationCalls; public bool Good; public bool Mixed; public bool VerifyDestinations; public bool RejectDestination; public int? ErrorStatus;
 public Task<PreviewObservation> Fetch(string url,string host,CancellationToken ct) { DestinationCalls++; var recognized = !RejectDestination || DestinationCalls != 1; return Task.FromResult(new PreviewObservation(url,"Fixture",[],null,"unknown","unknown",BusinessName:recognized ? "Independent business" : null,IsBusinessDetail:recognized)); }
 public Task<PreviewObservation> FetchForProfile(string url,string host,bool allLinks,string rules,CancellationToken ct) { if(url.Contains("/listing/",StringComparison.Ordinal) || url.Contains("/unknown/",StringComparison.Ordinal)) { var link=new Uri(url).GetLeftPart(UriPartial.Authority)+"/profile/"+new Uri(url).Segments[^1]; return Task.FromResult(new PreviewObservation(url,"Fixture",[],null,"unknown","unknown",CategoryListingLinks:VerifyDestinations ? null : [new(link)],ProfileLinkValues:new() { ["detail_link"]=[new("",link)] })); } if (!Good) return Task.FromResult(new PreviewObservation(url,"Fixture",[],null,"unknown","unknown")); var id=new Uri(url).Segments[^1]; var name="Business "+id; var phone="02112345678"; var entity=new PreviewStructuredEntity("organization",url,[new("name",name,null,name,"jsonld",null),new("telephone",phone,null,phone,"jsonld",null)]); var json=JsonSerializer.Serialize(new { @type="LocalBusiness", name, telephone=phone }).Replace("\"type\"", "\"@type\""); return Task.FromResult(new PreviewObservation(url,"Fixture",[],null,"unknown","unknown", StructuredEntities:[entity], ProfileJsonDocuments:[json])); }
 public Task<StructurePreviewObservation> FetchForStructure(string url,string host,CancellationToken ct) { Calls++; if(ErrorStatus is int status) throw new DiscoveryPreviewException("safe",status); var kind=Mixed ? (url.Contains("/listing/",StringComparison.Ordinal) ? "WebPage" : "Physician") : "LocalBusiness"; return Task.FromResult(new StructurePreviewObservation(new(url,"Fixture",[],null,"unknown","unknown"),"<main><a class=\"card\">", $"{{\"@type\":\"{kind}\",\"name\":\"[redacted]\",\"telephone\":\"[redacted]\"}}")); }
}
sealed class FakeHandler:HttpMessageHandler {
 public int Calls; public int SampleCount; public bool IncludePhone; public Func<Task>? Callback;
 protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken ct) { Calls++; using var request=JsonDocument.Parse(await req.Content!.ReadAsStringAsync(ct)); using var input=JsonDocument.Parse(request.RootElement.GetProperty("messages")[1].GetProperty("content").GetString()!); using var sample=JsonDocument.Parse(input.RootElement.GetProperty("sample").GetString()!); SampleCount=sample.RootElement.GetArrayLength(); if(Callback is not null) await Callback(); var sampleUrl=sample.RootElement[0].GetProperty("PageUrl").GetString()!; var isListing=sampleUrl.Contains("/listing/",StringComparison.Ordinal) || sampleUrl.Contains("/unknown/",StringComparison.Ordinal); var fields=isListing ? new List<object> { new {name="detail_link",method="css",selector="a.card",evidence="<a class=\"card\">"} } : new List<object> { new {name="name",method="jsonld",selector="$.name",evidence="\"name\":\"[redacted]\""} }; if(IncludePhone && !isListing) fields.Add(new {name="phone",method="jsonld",selector="$.telephone",evidence="\"telephone\":\"[redacted]\""}); var response=JsonSerializer.Serialize(new { done=true, message=new { content=JsonSerializer.Serialize(new { pageType=isListing ? "Listing" : "BusinessDetail", fields })}}); return new(HttpStatusCode.OK) { Content=new StringContent(response) }; }
}


