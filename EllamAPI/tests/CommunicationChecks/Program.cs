using Application;
using Domain;
using Infrastrcuture;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using EllamAPI;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.Options;

var sqlServer = args.Contains("--localdb") ? @"(localdb)\MSSQLLocalDB" : "localhost";
var name = "EllamMessageTest_" + Guid.NewGuid().ToString("N");
var options = new DbContextOptionsBuilder<EllamDbContext>().UseSqlServer($"Server={sqlServer};Database={name};Trusted_Connection=True;TrustServerCertificate=True").Options;
try
{
    await using var db = new EllamDbContext(options);
    await db.Database.MigrateAsync();
    var channel = new CommunicationChannel {Name="Fixture",Type="LiveChat",Status="Active",Direction="Both"};
    db.CommunicationChannels.Add(channel);
    var inbound = new CommunicationMessage {ChannelId=channel.Id, Subject="Question", Sender="Fixture visitor", Content="Need help", ExternalId="site:fixture",ThreadKey="one"};
    var draft = new CommunicationMessage {ChannelId=channel.Id,Subject="Review",Content="Do not send",Direction="Outbound",Status="Draft",ExternalId="campaign:fixture"};
    db.CommunicationMessages.AddRange(inbound,draft);
    for (var i=0;i<105;i++) db.CommunicationMessages.Add(new() {ChannelId=channel.Id,Subject="Sample "+i,Content="Fixture text", ThreadKey=i==1?"one":"another"});
    await db.SaveChangesAsync();
    var builder = WebApplication.CreateBuilder();
    builder.Logging.ClearProviders();
    builder.WebHost.UseUrls("http://127.0.0.1:0");
    builder.Services.AddDbContext<EllamDbContext>(o => o.UseSqlServer($"Server={sqlServer};Database={name};Trusted_Connection=True;TrustServerCertificate=True"));
    builder.Services.AddAuthentication("test").AddScheme<AuthenticationSchemeOptions, TestAuth>("test", _ => { });
    builder.Services.AddAuthorization();
    var campaignTest = await CampaignBridgeFixture.Create(db,builder);
    await using var app = builder.Build();
    app.UseAuthentication(); app.UseAuthorization(); app.MapCommunicationEndpoints(); app.MapCampaignEndpoints();
    await app.StartAsync();
    using var client = new HttpClient { BaseAddress = new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single()) };
    const string path="/api/v1/communications/messages";
    static void Check(bool state,string description){if(!state)throw new Exception(description);}
    void Role(string role){client.DefaultRequestHeaders.Remove("X-Test-Role");client.DefaultRequestHeaders.Add("X-Test-Role",role);}
    Check((await client.GetAsync(path)).StatusCode==HttpStatusCode.Unauthorized,"auth");
    Role("Auditor");
    var message=new MessageInput(channel.Id,null,"Inbound","Read","Question","Need help","Fixture visitor",1);
    var item=path+"/"+inbound.Id;
    Check((await client.PutAsJsonAsync(item,message)).StatusCode==HttpStatusCode.Forbidden,"auditor update");
    var page=await client.GetFromJsonAsync<System.Text.Json.JsonElement>(path+"?box=inbox&search=Sample&status=Unread&page=6&pageSize=20&channelId="+channel.Id);
    Check(page.GetProperty("total").GetInt32()==105 && page.GetProperty("items").GetArrayLength()==5,"search paging");
    var thread=await client.GetFromJsonAsync<System.Text.Json.JsonElement>(path+"?conversationOf="+inbound.Id);
    Check(thread.GetProperty("total").GetInt32()==2,"thread grouping");
    Role("Sales");
    Check((await client.PostAsJsonAsync(path,message with {Status="Draft"})).StatusCode==HttpStatusCode.BadRequest,"inbound draft");
    Check((await client.PutAsJsonAsync(item,message with {Content="modified"})).StatusCode==HttpStatusCode.Conflict,"external edits");
    Check((await client.PutAsJsonAsync(item,message)).IsSuccessStatusCode,"mark read");
    Check((await client.PutAsJsonAsync(item,message)).StatusCode==HttpStatusCode.Conflict,"stale revision");
    Check((await client.PutAsJsonAsync(item,message with {Status="Closed", Revision=2})).IsSuccessStatusCode,"close");
    Check((await client.PutAsJsonAsync(item,message with {Revision=3})).StatusCode==HttpStatusCode.Conflict,"reopening closed message");
    Role("Admin");
    var protectedPath=path+"/"+draft.Id;
    Check((await client.PutAsJsonAsync(protectedPath,message with {Direction="Outbound",Status="Sent"})).StatusCode==HttpStatusCode.Conflict,"campaign draft");
    Check((await client.PostAsJsonAsync(protectedPath+"/receipts",new ReceiptInput("ManualNote","note"))).StatusCode==HttpStatusCode.Conflict,"external receipt");
    Check((await client.PostAsJsonAsync(item+"/receipts",new ReceiptInput("Delivered","fake"))).StatusCode==HttpStatusCode.BadRequest,"fake receipt");
    Check(await db.CommunicationReceipts.CountAsync(x=>x.MessageId==inbound.Id && x.Kind=="Workflow")==2,"workflow history");
    var note=await client.PostAsJsonAsync(path,message with {ChannelId=null, Subject="Manual",Status="Unread"});
    Check(note.StatusCode==HttpStatusCode.Created,"manual entry");
    var notePath=note.Headers.Location!.ToString()+"/receipts";
    Check((await client.PostAsJsonAsync(notePath,new ReceiptInput("ManualNote","Record follow-up"))).IsSuccessStatusCode,"follow-up note");
    using var visitor = new HttpClient { BaseAddress = client.BaseAddress };
    var chat="/api/v1/communications/public/"+channel.Id;
    visitor.DefaultRequestHeaders.Add("X-Ellam-Visitor",new string('a',64));
    var question=new ChannelGateway.VisitorMessage("Visitor","Synthetic chat",Guid.NewGuid());
    Check((await visitor.PostAsJsonAsync(chat,question)).IsSuccessStatusCode,"live chat submit");
    Check((await visitor.PostAsJsonAsync(chat,question)).IsSuccessStatusCode,"question replay");
    var original=await db.CommunicationMessages.AsNoTracking().SingleAsync(m=>m.Content=="Synthetic chat");
    var reply=await client.PostAsJsonAsync(path+"/"+original.Id+"/reply",new ChannelGateway.Reply("Synthetic response",Guid.NewGuid()));
    Check(reply.IsSuccessStatusCode,"live chat reply "+reply.StatusCode);
    async Task<int> CountChat() => (await visitor.GetFromJsonAsync<System.Text.Json.JsonElement>(chat)).GetProperty("items").GetArrayLength();
    Check(await CountChat()==2,"live chat history");
    visitor.DefaultRequestHeaders.Remove("X-Ellam-Visitor");
    visitor.DefaultRequestHeaders.Add("X-Ellam-Visitor",new string('b',64));
    Check(await CountChat()==0,"cross-visitor exposure");
    Role("Admin");
    await campaignTest.Verify(client,db);
    await app.StopAsync();
    Console.WriteLine("Message HTTP permissions, search, pagination, conversation, history, status and receipt integrity passed.");
}
finally
{
    await using var master = new SqlConnection($"Server={sqlServer};Database=master;Trusted_Connection=True;TrustServerCertificate=True");
    await master.OpenAsync();
    await using var command = master.CreateCommand();
    command.CommandText = $"IF DB_ID('{name}') IS NOT NULL BEGIN ALTER DATABASE [{name}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{name}]; END";
    await command.ExecuteNonQueryAsync();
}

public sealed class TestAuth(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var role = Request.Headers["X-Test-Role"].ToString();
        if (role == "") return Task.FromResult(AuthenticateResult.NoResult());
        var identity = new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "operator"), new Claim(ClaimTypes.Role, role)], Scheme.Name);
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name)));
    }
}
