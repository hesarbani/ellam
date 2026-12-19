using Application;
using Domain;
using EllamAPI;
using Infrastrcuture;
using Microsoft.EntityFrameworkCore;
using System.Net;
using System.Text.Json;

sealed class CampaignBridgeFixture : HttpMessageHandler
{
    readonly Contact[] people=[new() { Name="Test A",BusinessPhone="09000000000" },new() { Name="Test B",BusinessPhone="09000000001" }];
    readonly CommunicationChannel channel=new() {Name="Synthetic SMS",Type="Sms",Status="Active",Direction="Outbound",IntervalSeconds=0};
    readonly Campaign campaign=new() {Name="Fixture campaign",ProviderMode="manual-sms",Purpose="test",Product="Synthetic",
        Audience="Sample",Channel="Sms",DeliveryChannel=PermissionChannel.Sms,Budget=100,MessageContent="Synthetic message",Goal="Test",
        StartsOn=DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-1)),EndsOn=DateOnly.FromDateTime(DateTime.UtcNow.AddDays(1))};
    int calls;
    Guid lastId;

    public static async Task<CampaignBridgeFixture> Create(EllamDbContext db,WebApplicationBuilder builder)
    {
        var test=new CampaignBridgeFixture();
        var c=test.campaign;
        var product=new Product {Name=c.Product,Status=ProductStatus.Active,PriceModel=ProductPriceModel.Negotiated};
        var group=new CustomerSegment {Name=c.Audience,ProductId=product.Id,UpdatedBy="operator"};
        c.AudienceSegmentId=group.Id;
        c.ProductId=product.Id;
        c.ProductUpdatedAt=product.UpdatedAt;
        db.AddRange(product,group,test.channel,c);
        foreach(var person in test.people)
        {
            db.Contacts.Add(person);
            db.ContactPermissions.Add(new() {ContactId=person.Id,Purpose=c.Purpose,Channel=PermissionChannel.Sms,
                Decision=PermissionDecision.Granted,Evidence="Synthetic",ActorId="operator"});
        }
        await db.SaveChangesAsync();
        var commands=new CampaignCommands(new CampaignRepository(db));
        if((await commands.SubmitForReview(c.Id,c.Revision,"operator",default)).Item==null ||
            (await commands.AcknowledgeContentReview(c.Id,c.Revision,"operator",default)).Item==null)
            throw new Exception("Test campaign did not reach review.");
        var account=builder.Configuration.GetSection($"Communications:Accounts:{test.channel.Id}");
        account["EnableCampaignSms"]="true";
        account["BridgeUrl"]="https://gateway.invalid/test";
        account["BridgeSecret"]=Guid.NewGuid().ToString("N");
        account["DeliverySecret"]=Guid.NewGuid().ToString("N");
        account["CampaignCurrency"]="IRR";
        account["CampaignUnitCost"]="45";
        for(int i=0;i<test.people.Length;i++) account["AllowedRecipients:"+i]=test.people[i].BusinessPhone;
        builder.Services.AddScoped<ICampaignRepository,CampaignRepository>();
        builder.Services.AddScoped<CampaignCommands>();
        builder.Services.AddScoped<CampaignQueries>();
        builder.Services.AddScoped<ICampaignReviewHistory,CampaignReviewHistory>();
        builder.Services.AddScoped<IJobQueue,SqlJobQueue>();
        builder.Services.AddScoped<IContactConsentEvaluator,ContactConsentEvaluator>();
        builder.Services.AddSingleton(new ChannelTransport(new HttpClient(test)));
        return test;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
    {
        Interlocked.Increment(ref calls);
        using var body=JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
        lastId=body.RootElement.GetProperty("requestId").GetGuid();
        if(request.RequestUri!.Host!="gateway.invalid" || body.RootElement.GetProperty("text").GetString()!=campaign.MessageContent)
            throw new InvalidDataException();
        if(calls==2) throw new HttpRequestException("Simulated network loss");
        return new(HttpStatusCode.OK) {Content=JsonContent.Create(new {ok=true,id="accepted"})};
    }

    public async Task Verify(HttpClient client,EllamDbContext db)
    {
        var root=$"/api/v1/campaigns/{campaign.Id}";
        var revision=campaign.Revision;
        var data=new {revision,channelId=channel.Id,contactIds=people.Select(x=>x.Id)};
        var result=await client.PostAsJsonAsync(root+"/prepare-sms",data);
        if(!result.IsSuccessStatusCode || calls!=0) throw new Exception("Preparation error "+result.StatusCode);
        var drafts=await db.CommunicationMessages.AsNoTracking().Where(m=>m.ChannelId==channel.Id).ToArrayAsync();
        if(drafts.Length!=2) throw new Exception("Missing drafts");
        var paused=await client.PostAsJsonAsync(root+"/sms-control",new {revision,action="pause"});
        var state=await client.GetFromJsonAsync<JsonElement>(root+"/sms-drafts?page=1");
        if(!paused.IsSuccessStatusCode || !state.GetProperty("paused").GetBoolean() ||
            state.GetProperty("costs")[0].GetProperty("held").GetDecimal()!=90m) throw new Exception("Stop or cost summary failed");
        var stopped=await client.PostAsJsonAsync(root+"/sms-drafts/"+drafts[0].Id+"/confirm",new {revision,confirmation="SEND_SMS"});
        if(stopped.StatusCode!=HttpStatusCode.Conflict || calls!=0) throw new Exception("Paused SMS may not be sent");
        (await client.PostAsJsonAsync(root+"/sms-control",new {revision,action="resume"})).EnsureSuccessStatusCode();
        foreach(var draft in drafts)
        {
            var confirm=root+"/sms-drafts/"+draft.Id+"/confirm";
            var previous=calls;
            var pair=await Task.WhenAll(Enumerable.Range(0,2).Select(_=>client.PostAsJsonAsync(confirm,new {revision,confirmation="SEND_SMS"})));
            var expected=previous==0 ? HttpStatusCode.OK : HttpStatusCode.BadGateway;
            if(pair.Count(x=>x.StatusCode==HttpStatusCode.Conflict)!=1 || pair.Count(x=>x.StatusCode==expected)!=1 ||
                calls!=previous+1 || lastId!=draft.Id) throw new Exception("Reservation or dispatch failed "+string.Join(",",pair.Select(x=>x.StatusCode)));
            var saved=await db.CommunicationMessages.AsNoTracking().SingleAsync(m=>m.Id==draft.Id);
            if(saved.Status!=(previous==0?"Sent":"Unconfirmed")) throw new Exception("Wrong response handling");
        }
        Console.WriteLine("Simulated bridge: concurrent confirmations, stable request ID, network loss and no replay passed.");
    }
}
