using Domain;
using EllamAPI;
using Infrastrcuture;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.EntityFrameworkCore;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

var dbName = "EllamDeliveryTest_" + Guid.NewGuid().ToString("N");
var connection = $@"Server=(localdb)\MSSQLLocalDB;Database={dbName};Trusted_Connection=True;TrustServerCertificate=True";
await using var db = new EllamDbContext(new DbContextOptionsBuilder<EllamDbContext>().UseSqlServer(connection).Options);
try
{
    await db.Database.MigrateAsync();
    var channel = new CommunicationChannel {Name="Fixture", Type="Sms", Direction="Outbound", Status="Active"};
    db.CommunicationChannels.Add(channel);
    var sent = new CommunicationMessage {ChannelId=channel.Id,Direction="Outbound",Status="Sending",ExternalId="send:fixture"};
    db.CommunicationMessages.Add(sent);
    db.CommunicationReceipts.Add(new() {MessageId=sent.Id,Kind="BridgeDelivery",Status="Reserved",ActorId="fixture"});
    await db.SaveChangesAsync();
    var secret = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    var builder = WebApplication.CreateBuilder();
    builder.Logging.ClearProviders();
    builder.WebHost.UseUrls("http://127.0.0.1:0");
    builder.Services.AddDbContext<EllamDbContext>(o=>o.UseSqlServer(connection));
    var prefix = $"Communications:Accounts:{channel.Id}:";
    builder.Configuration[prefix+"BridgeUrl"]="https://example.invalid/";
    builder.Configuration[prefix+"DeliverySecret"]=secret;
    await using var app = builder.Build();
    app.MapPost("/hooks/{id:guid}/delivery",(Guid id,HttpRequest request,IConfiguration config,EllamDbContext context,CancellationToken ct) =>
        ChannelGateway.Delivery(id,request,config,context,ct));
    await app.StartAsync();
    using var client = new HttpClient { BaseAddress = new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single()) };
    async Task Send(string status, int expected, int offset=0, bool corrupt=false, Guid? requestId=null)
    {
        var time = DateTimeOffset.UtcNow.ToUnixTimeSeconds()+offset;
        var body = JsonSerializer.Serialize(new {requestId=requestId??sent.Id,status});
        var signature = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret),Encoding.UTF8.GetBytes($"delivery.{channel.Id:N}.{time}.{body}"));
        using var request = new HttpRequestMessage(HttpMethod.Post,$"/hooks/{channel.Id}/delivery");
        request.Content = new StringContent(body,Encoding.UTF8,"application/json");
        request.Headers.Add("X-Ellam-Timestamp",time.ToString());
        request.Headers.Add("X-Ellam-Signature",corrupt ? new string('0',64) : Convert.ToHexString(signature));
        using var response = await client.SendAsync(request);
        if ((int)response.StatusCode != expected) throw new Exception($"Expected {expected}, got {response.StatusCode}");
    }
    await Send("Delivered",401,corrupt:true);
    await Send("Delivered",401,-3600);
    await Send("Delivered",401,3600);
    await Send("Sent",400);
    await Send("Delivered",404,requestId:Guid.NewGuid());
    await Task.WhenAll(Enumerable.Range(0,6).Select(_=>Send("Delivered",204)));
    await Send("Undeliverable",409);
    var current = await db.CommunicationMessages.AsNoTracking().SingleAsync();
    if (current.Status!="Delivered" || current.Revision!=2 || await db.CommunicationReceipts.CountAsync(r=>r.Status=="Delivered")!=1)
        throw new Exception("Receipt replay or invalid transition.");
    await app.StopAsync();
    Console.WriteLine("Signed delivery HTTP, clock, forgery, concurrency, replay and terminal-state checks passed.");
}
finally { await db.Database.EnsureDeletedAsync(); }
