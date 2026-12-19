using Application;
using Domain;
using Infrastrcuture;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;
using System.Globalization;
using Microsoft.Data.SqlClient;

namespace EllamAPI;

public static class OpportunityEndpoints
{
    private static readonly string[] Editors = [AppRoles.Owner, AppRoles.Admin, AppRoles.Sales];
    private sealed record LinkInput(int Revision, Guid ContactId, string? AssignedTo);
    private sealed record QuoteInput(int Revision, decimal Quantity, decimal? NegotiatedPrice, string? CurrencyCode, string? Terms, DateOnly ValidUntil);
    private sealed record ContractInput(int Revision, int VersionNo, string ContractNumber);
    private sealed record Quote(int VersionNo, int PriceRevision, decimal Quantity, string PriceUnit,
        decimal UnitPrice, decimal Total, string CurrencyCode, string Terms, DateOnly ValidUntil);
    private sealed record Event(int Revision, string ActionName, string StageName, string ActorId,
        string AssignedTo, DateTimeOffset OccurredAt, string? ContractNumber);

    public static void MapOpportunityEndpoints(this WebApplication app)
    {
        var api = app.MapGroup("/api/v1/opportunities").RequireAuthorization();
        api.MapGet("/", async (OpportunityQueries queries, CancellationToken ct) => Results.Ok(await queries.List(ct)));
        api.MapGet("/pipeline", Pipeline);
        var write = api.MapGroup("").RequireAuthorization(policy => policy.RequireRole(Editors));
        write.MapPost("/", (OpportunityInput input, OpportunityCommands commands, EllamDbContext db, ClaimsPrincipal actor, CancellationToken ct)
            => Save(null, input, commands, db, actor, ct));
        write.MapPut("/{id:guid}", (Guid id, OpportunityInput input, OpportunityCommands commands, EllamDbContext db, ClaimsPrincipal actor, CancellationToken ct)
            => Save(id, input, commands, db, actor, ct));
        write.MapPost("/{id:guid}/stage", async Task<IResult> (Guid id, OpportunityStageInput input, OpportunityCommands commands, EllamDbContext db, ClaimsPrincipal actor, CancellationToken ct) =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var row = await commands.Move(id, input, ct);
            if (row is null) return Conflict();
            await Audit(db, row, actor, "Stage", ct);
            await tx.CommitAsync(ct);
            return Results.Ok(row);
        });
        write.MapDelete("/{id:guid}", async Task<IResult> (Guid id, int? revision, OpportunityCommands commands, EllamDbContext db, ClaimsPrincipal actor, CancellationToken ct) =>
        {
            if (revision is null or < 1) return Invalid("نسخه فرصت معتبر نیست.");
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var row = await db.Opportunities.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
            if (row is null || !await commands.Delete(id, revision.Value, ct)) return Conflict();
            row.Revision++;
            await Audit(db, row, actor, "Deleted", ct);
            await tx.CommitAsync(ct);
            return Results.NoContent();
        }).RequireAuthorization(policy => policy.RequireRole(AppRoles.Owner, AppRoles.Admin));
        write.MapGet("/{id:guid}/file", FileDetails);
        write.MapGet("/{id:guid}/choices", Choices);
        write.MapPut("/{id:guid}/link", Link);
        write.MapPost("/{id:guid}/quotes", AddQuote);
        write.MapPost("/{id:guid}/contracts", AddContract);
    }

    private static IResult Invalid(string error) => Results.BadRequest(new { error });
    private static IResult Conflict() => Results.Conflict(new { error = "فرصت تغییر کرده یا این عملیات در مرحله فعلی مجاز نیست. فهرست را تازه کنید." });
    private static Task Audit(EllamDbContext db, Opportunity row, ClaimsPrincipal actor, string action, CancellationToken ct)
        => db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO dbo.SalesEvents(OpportunityId,Revision,ActionName,StageName,ActorId,AssignedTo)
            VALUES ({row.Id},{row.Revision},{action},{row.Stage.ToString()},{actor.FindFirstValue(ClaimTypes.NameIdentifier)},{row.AssignedTo})
            """, ct);

    private static IQueryable<string> Agents(EllamDbContext db) =>
        (from user in db.Users
         join membership in db.UserRoles on user.Id equals membership.UserId
         join role in db.Roles on membership.RoleId equals role.Id
         where user.UserName != null && user.UserName.Length <= 150 && Editors.Contains(role.Name!)
            && (user.LockoutEnd == null || user.LockoutEnd <= DateTimeOffset.UtcNow)
         select user.UserName!).Distinct();

    private static async Task<IResult> Save(Guid? id, OpportunityInput input, OpportunityCommands commands,
        EllamDbContext db, ClaimsPrincipal actor, CancellationToken ct)
    {
        if (OpportunityCommands.Validate(input) is { } error) return Invalid(error);
        if (id.HasValue && input.Revision is null or < 1) return Invalid("نسخه فرصت معتبر نیست.");
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var previous = id.HasValue ? await db.Opportunities.SingleOrDefaultAsync(x => x.Id == id.Value, ct) : null;
        if (id.HasValue && previous?.Stage != OpportunityStage.Identified) return Conflict();
        var assigned = input.AssignedTo?.Trim() ?? "";
        if (assigned.Length > 0 && !await Agents(db).ContainsAsync(assigned, ct)) return Invalid("مسئول باید کاربر فعال فروش، مدیر یا مالک باشد.");
        bool changedOrganization = previous != null && previous.OrganizationId != input.OrganizationId;
        var row = id.HasValue ? await commands.Update(id.Value, input, ct) : await commands.Create(input, ct);
        if (row is null) return id.HasValue ? Conflict() : Invalid("محصول یا کسب‌وکار پیدا نشد.");
        if (changedOrganization)
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM dbo.SalesLinks WHERE OpportunityId={row.Id}", ct);
        await Audit(db, row, actor, id.HasValue ? "Edited" : "Created", ct);
        await tx.CommitAsync(ct);
        return Results.Ok(row);
    }

    private static async Task<IResult> Pipeline(int page, string? search, OpportunityStage? stage, string? mode,
        EllamDbContext db, ClaimsPrincipal actor, CancellationToken ct)
    {
        if (page is < 1 or > 1000000 || search?.Length > 150 || (stage.HasValue && !Enum.IsDefined(stage.Value))) return Invalid("فیلتر نامعتبر است.");
        var query = db.Opportunities.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(search))
            query = query.Where(x => x.Title.Contains(search) || x.Evidence.Contains(search) || x.AssignedTo.Contains(search));
        query = mode switch
        {
            "handoffs" => query.Where(x => x.Stage != OpportunityStage.Won && x.Stage != OpportunityStage.Lost),
            "quotes" => query.Where(x => x.Stage == OpportunityStage.Proposal || x.Stage == OpportunityStage.Negotiation || x.Stage == OpportunityStage.Won),
            "deals" => query.Where(x => x.Stage == OpportunityStage.Won || x.Stage == OpportunityStage.Negotiation),
            _ => query
        };
        var counts = await query.GroupBy(x => x.Stage).Select(g => new { stage = g.Key, total = g.Count() }).ToListAsync(ct);
        if (stage.HasValue) query = query.Where(x => x.Stage == stage.Value);
        var items = await (from row in query
                           join org in db.Organizations on row.OrganizationId equals org.Id
                           join product in db.Products on row.ProductId equals product.Id
                           orderby row.CreatedAt descending, row.Id
                           select new { row, organization = org.Name, product = product.Name })
                           .Skip((page - 1) * 20).Take(20).ToListAsync(ct);
        return Results.Ok(new { counts, items, canEdit = Editors.Any(actor.IsInRole),
            canDelete = actor.IsInRole(AppRoles.Owner) || actor.IsInRole(AppRoles.Admin) });
    }

    private static async Task<IResult> Choices(Guid id, string kind, int page, string? search, EllamDbContext db, CancellationToken ct)
    {
        if (page is < 1 or > 1000000 || search?.Length > 150) return Invalid("فیلتر نامعتبر است.");
        var row = await db.Opportunities.FindAsync([id], ct);
        if (row is null) return Results.NotFound();
        search ??= "";
        var skip = (page - 1) * 20;
        if (kind == "agents")
        {
            var agents = Agents(db).Where(x => x.Contains(search));
            return Results.Ok(new { total = await agents.CountAsync(ct), items = await agents.OrderBy(x => x)
                .Skip(skip).Take(20).Select(x => new { id = x, name = x }).ToListAsync(ct) });
        }
        var contacts = db.Contacts.Where(x => x.OrganizationId == row.OrganizationId && x.Name.Contains(search));
        return Results.Ok(new { total = await contacts.CountAsync(ct), items = await contacts.OrderBy(x => x.Name).ThenBy(x => x.Id)
            .Skip(skip).Take(20).Select(x => new { x.Id, x.Name }).ToListAsync(ct) });
    }

    private static IQueryable<Quote> Quotes(EllamDbContext db, Guid id) =>
        db.Database.SqlQuery<Quote>($"SELECT VersionNo,PriceRevision,Quantity,PriceUnit,UnitPrice,Total,CurrencyCode,Terms,ValidUntil FROM dbo.SalesQuotes WHERE OpportunityId={id}");

    private static IQueryable<Guid> ContactIds(EllamDbContext db, Guid id) =>
        db.Database.SqlQuery<Guid>($"SELECT ContactId AS [Value] FROM dbo.SalesLinks WHERE OpportunityId={id}");

    private static IQueryable<Event> Events(EllamDbContext db, Guid id) =>
        db.Database.SqlQuery<Event>($"""
            SELECT e.Revision,e.ActionName,e.StageName,e.ActorId,e.AssignedTo,e.OccurredAt,c.ContractNumber
            FROM dbo.SalesEvents e LEFT JOIN dbo.SalesContracts c
            ON c.OpportunityId=e.OpportunityId AND c.Revision=e.Revision WHERE e.OpportunityId={id}
            """);

    private static async Task<IResult> FileDetails(Guid id, int page, EllamDbContext db, CancellationToken ct)
    {
        if (page is < 1 or > 1000000) return Invalid("صفحه نامعتبر است.");
        var row = await db.Opportunities.FindAsync([id], ct);
        if (row is null) return Results.NotFound();
        var contactId = await ContactIds(db, id).SingleOrDefaultAsync(ct);
        var contact = await db.Contacts.Where(x => x.Id == contactId && x.OrganizationId == row.OrganizationId)
            .Select(x => new { x.Id, x.Name }).SingleOrDefaultAsync(ct);
        var product = await db.Products.Where(x => x.Id == row.ProductId)
            .Select(x => new { x.PriceModel, x.CurrencyCode, x.PriceUnit, x.MinimumOrderQuantity, x.PriceValidTo }).SingleAsync(ct);
        var skip = (page - 1) * 10;
        var quotes = await Quotes(db, id).OrderByDescending(x => x.VersionNo).Skip(skip).Take(10).ToListAsync(ct);
        var events = await Events(db, id).OrderByDescending(x => x.Revision).Skip(skip).Take(10).ToListAsync(ct);
        var total = await Events(db, id).CountAsync(ct);
        var contract = await db.Database.SqlQuery<string>($"SELECT ContractNumber AS [Value] FROM dbo.SalesContracts WHERE OpportunityId={id}").SingleOrDefaultAsync(ct);
        return Results.Ok(new { row, product, contact, quotes, events, total, contract });
    }

    private static async Task<Opportunity?> Reserve(EllamDbContext db, Guid id, int revision, CancellationToken ct)
    {
        // Acquire the write lock before reading related rows. Every successful operation advances the same revision.
        var changed = await db.Opportunities.Where(x => x.Id == id && x.Revision == revision)
            .ExecuteUpdateAsync(set => set.SetProperty(x => x.Revision, x => x.Revision + 1), ct);
        return changed == 1 ? await db.Opportunities.FindAsync([id], ct) : null;
    }

    private static async Task<IResult> Link(Guid id, LinkInput input, EllamDbContext db, ClaimsPrincipal actor, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var row = await Reserve(db, id, input.Revision, ct);
        if (row is null || row.Stage is OpportunityStage.Won or OpportunityStage.Lost) return Conflict();
        var assigned = input.AssignedTo?.Trim();
        if (string.IsNullOrEmpty(assigned) || assigned.Length > 150 || !await Agents(db).ContainsAsync(assigned, ct))
            return Invalid("مسئول فعال انتخاب کنید.");
        if (!await db.Database.SqlQuery<Guid>($"SELECT Id AS [Value] FROM dbo.Contacts WITH (UPDLOCK) WHERE Id={input.ContactId} AND OrganizationId={row.OrganizationId}").AnyAsync(ct))
            return Invalid("مخاطب باید متعلق به کسب‌وکار فرصت باشد.");
        if (await Quotes(db, id).AnyAsync(ct) && await ContactIds(db, id).SingleOrDefaultAsync(ct) != input.ContactId)
            return Invalid("پس از صدور پیشنهاد امکان تغییر مخاطب وجود ندارد.");
        row.AssignedTo = assigned;
        await db.SaveChangesAsync(ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM dbo.SalesLinks WHERE OpportunityId={id};
            INSERT INTO dbo.SalesLinks(OpportunityId,ContactId) VALUES ({id},{input.ContactId})
            """, ct);
        await Audit(db, row, actor, "Assigned", ct);
        await tx.CommitAsync(ct);
        return Results.Ok(row);
    }

    private static async Task<IResult> AddQuote(Guid id, QuoteInput input, EllamDbContext db, ClaimsPrincipal actor, CancellationToken ct)
    {
        var date = DateOnly.FromDateTime(DateTime.UtcNow);
        if (input.Terms?.Length > 1000 || input.ValidUntil < date || input.Quantity is <= 0 or > 9999999999999999.999m ||
            decimal.Round(input.Quantity, 3) != input.Quantity) return Invalid("تعداد، تاریخ اعتبار یا شرایط پیشنهاد نامعتبر است.");
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var row = await Reserve(db, id, input.Revision, ct);
        if (row is null || row.Stage is not (OpportunityStage.Proposal or OpportunityStage.Negotiation)) return Conflict();
        var contactId = await ContactIds(db, id).SingleOrDefaultAsync(ct);
        if (!await db.Contacts.AnyAsync(x => x.Id == contactId && x.OrganizationId == row.OrganizationId, ct)
            || !await Agents(db).ContainsAsync(row.AssignedTo, ct)) return Invalid("ابتدا مخاطب و مسئول فعال را ثبت کنید.");
        var product = await db.Products.SingleAsync(x => x.Id == row.ProductId, ct);
        if (product.Status != ProductStatus.Active || input.ValidUntil > product.PriceValidTo)
            return Invalid("محصول باید فعال و قیمت تا پایان اعتبار پیشنهاد معتبر باشد.");
        var rate = await PriceVersions.Calculate(db, product, input.Quantity, date, ct);
        var currency = product.CurrencyCode ?? input.CurrencyCode;
        if (product.PriceModel == ProductPriceModel.Negotiated && rate.Revision > 0 &&
            !(product.PriceValidFrom > date) && input.Quantity >= product.MinimumOrderQuantity)
        {
            if (input.NegotiatedPrice is not decimal price || price is <= 0 or > 9999999999999999.99m ||
                decimal.Round(price, 2) != price || currency is not ("IRR" or "IRT"))
                return Invalid("قیمت توافقی و ارز معتبر لازم است.");
            try
            {
                var total = decimal.Round(input.Quantity * price, 2, MidpointRounding.AwayFromZero);
                if (total > 9999999999999999.99m) return Invalid("مبلغ بیش از حد مجاز است.");
                rate = new(rate.Revision, price, total, null);
            }
            catch (OverflowException) { return Invalid("مبلغ بیش از حد مجاز است."); }
        }
        if (rate.Reason != null) return Invalid(rate.Reason);
        var version = await Quotes(db, id).CountAsync(ct) + 1;
        var quantity = input.Quantity.ToString(CultureInfo.InvariantCulture);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO dbo.SalesQuotes(OpportunityId,VersionNo,Revision,PriceRevision,ProductId,ContactId,
                Quantity,PriceUnit,UnitPrice,Total,CurrencyCode,Terms,ValidUntil)
            VALUES ({id},{version},{row.Revision},{rate.Revision},{product.Id},{contactId},
                CONVERT(decimal(19,3),{quantity}),{product.PriceUnit},{rate.UnitPrice},{rate.Total},
                {currency},{input.Terms ?? ""},{input.ValidUntil})
            """, ct);
        await Audit(db, row, actor, "Quote", ct);
        await tx.CommitAsync(ct);
        return Results.Ok(row);
    }

    private static async Task<IResult> AddContract(Guid id, ContractInput input, EllamDbContext db, ClaimsPrincipal actor, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(input.ContractNumber) || input.ContractNumber.Length > 80) return Invalid("شماره قرارداد لازم است.");
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var row = await Reserve(db, id, input.Revision, ct);
        if (row is null || row.Stage is not (OpportunityStage.Negotiation or OpportunityStage.Won)) return Conflict();
        var quote = await Quotes(db, id).OrderByDescending(x => x.VersionNo).FirstOrDefaultAsync(ct);
        if (quote is null || quote.VersionNo != input.VersionNo || quote.ValidUntil < DateOnly.FromDateTime(DateTime.UtcNow))
            return Invalid("فقط آخرین نسخه معتبر پیشنهاد قابل ثبت است.");
        row.Stage = OpportunityStage.Won;
        row.ExpectedValue = quote.Total;
        await db.SaveChangesAsync(ct);
        try
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO dbo.SalesContracts(OpportunityId,VersionNo,ContractNumber,Revision)
                VALUES ({id},{input.VersionNo},{input.ContractNumber.Trim()},{row.Revision})
                """, ct);
        }
        catch (SqlException ex) when (ex.Number is 2601 or 2627)
        {
            return Results.Conflict(new { error = "شماره قرارداد تکراری است یا این فرصت قبلاً قرارداد دارد." });
        }
        await Audit(db, row, actor, "Contract", ct);
        await tx.CommitAsync(ct);
        return Results.Ok(row);
    }
}
