using Application;
using Domain;
using System.Security.Claims;
namespace EllamAPI;

public static class CatalogEndpoints
{
    public static void MapCatalogEndpoints(this WebApplication app)
    {
        var products = app.MapGroup("/api/v1/products").RequireAuthorization();
        products.MapGet("/", async (CatalogQueries queries, CancellationToken ct) => Results.Ok(await queries.Products(ct)));
        products.MapGet("/{id:guid}", async (Guid id, CatalogQueries queries, CancellationToken ct) => await queries.Product(id, ct) is { } item ? Results.Ok(item) : Results.NotFound());
        products.MapGet("/{id:guid}/price-preview", async (Guid id, decimal quantity, DateOnly? on, CatalogQueries queries, CancellationToken ct) =>
        {
            var item = await queries.Product(id, ct);
            if (item is null) return Results.NotFound();
            if (quantity <= 0 || quantity > 9999999999999999.99m || decimal.Round(quantity, 3) != quantity) return Results.BadRequest(new { error = "تعداد باید مثبت و حداکثر سه رقم اعشار داشته باشد." });
            var date = on ?? DateOnly.FromDateTime(DateTime.UtcNow);
            var valid = (!item.PriceValidFrom.HasValue || item.PriceValidFrom <= date) && (!item.PriceValidTo.HasValue || item.PriceValidTo >= date);
            var negotiable = item.PriceModel == ProductPriceModel.Negotiated;
            if (!negotiable && item.PriceAmount.HasValue && quantity > decimal.MaxValue / item.PriceAmount.Value) return Results.BadRequest(new { error = "مبلغ کل از محدوده قابل محاسبه خارج است." });
            var eligible = valid && quantity >= item.MinimumOrderQuantity && !negotiable && item.PriceAmount.HasValue && item.CurrencyCode is not null;
            decimal? total = eligible ? decimal.Round(item.PriceAmount!.Value * quantity, 2, MidpointRounding.AwayFromZero) : null;
            return Results.Ok(new { item.Id, item.Name, item.PriceModel, item.PriceAmount, item.PriceUnit, item.CurrencyCode, item.MinimumOrderQuantity, item.PriceValidFrom, item.PriceValidTo, quantity, date, isValid = valid, isNegotiable = negotiable, isEligible = eligible, total, reason = !valid ? "قیمت در این تاریخ معتبر نیست." : quantity < item.MinimumOrderQuantity ? "تعداد کمتر از حداقل سفارش است." : item.CurrencyCode is null ? "ارز این قیمت هنوز تأیید نشده است." : negotiable ? "قیمت نیازمند توافق انسانی است." : (string?)null });
        });
        products.MapGet("/{id:guid}/knowledge", async (Guid id, ProductKnowledgeService service, CancellationToken ct) => await service.Get(id, ct) is { } knowledge ? Results.Ok(knowledge) : Results.NotFound());
        products.MapDelete("/{id:guid}/knowledge/questions/{questionId:guid}", async (Guid id, Guid questionId, int? revision, IProductKnowledgeRepository repository, CancellationToken ct) =>
            revision is null or < 0 ? Results.BadRequest(new { error = "نسخه پاسخ معتبر نیست." }) : await repository.DeleteQuestion(id, questionId, revision.Value, ct) ? Results.NoContent() : Results.Conflict(new { error = "سؤال یا پاسخ هم‌زمان تغییر کرده است؛ اطلاعات را دوباره دریافت کنید." })
        ).RequireAuthorization(policy => policy.RequireRole(AppRoles.Owner, AppRoles.Admin));
        products.MapPost("/{id:guid}/knowledge/questions/generate", async (Guid id, CatalogQueries catalog, ProductKnowledgeService service, IProductKnowledgeRepository repository, ProductQuestionGenerator generator, CancellationToken ct) => {
            var product = await catalog.Product(id, ct);
            var knowledge = await service.Get(id, ct);
            if (product is null || knowledge is null) return Results.NotFound();
            var facts = knowledge.Fields.Where(x => x.Status == "Confirmed" && !string.IsNullOrWhiteSpace(x.Value)).Take(20).Select(x => $"{x.Question}: {x.Value}".Length > 1200 ? $"{x.Question}: {x.Value}"[..1200] : $"{x.Question}: {x.Value}").ToArray();
            try {
                var questions = await generator.Generate(product.Name, product.Description, facts, ct);
                if (!await repository.AddQuestions(id, product.UpdatedAt, questions, ct)) return Results.Conflict(new { error = "اطلاعات محصول تغییر کرده یا محدودیت تعداد سؤال تکمیل شده است." });
                return Results.Ok(await service.Get(id, ct));
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (TaskCanceledException) { return Results.Problem("مدل در زمان مجاز پاسخ نداد؛ مدل کوچک‌تر یا سخت‌افزار سریع‌تر را بررسی کنید.", statusCode: 504); }
            catch (Exception ex) when (ex is ProductAiAnalysisException or HttpRequestException or TaskCanceledException or IOException or System.Security.Cryptography.CryptographicException) { return Results.Problem("تولید سؤال در دسترس نیست؛ تنظیمات هوش مصنوعی و مدل را بررسی کنید.", statusCode: 503); }
        }).RequireAuthorization(policy => policy.RequireRole(AppRoles.Owner, AppRoles.Admin));
        products.MapPost("/{id:guid}/knowledge/analyze", async (Guid id, ClaimsPrincipal principal, CatalogQueries catalog, ProductKnowledgeService service, IProductKnowledgeRepository repository, ProductAiAnalyzer analyzer, CancellationToken ct) => {
            var actor = principal.FindFirstValue(ClaimTypes.NameIdentifier);
            if (string.IsNullOrEmpty(actor)) return Results.Unauthorized();
            var product = await catalog.Product(id, ct);
            var knowledge = await service.Get(id, ct);
            if (product is null || knowledge is null) return Results.NotFound();
            var eligible = knowledge.Fields.Where(x => x.Status != "Confirmed" && !x.Key.StartsWith("ai_", StringComparison.Ordinal)).ToDictionary(x => x.Key, StringComparer.Ordinal);
            if (eligible.Count == 0) return Results.Ok(knowledge);
            try {
                var proposed = await analyzer.AnalyzeAsync(product.Name, product.Description, eligible.Keys.ToArray(), ct);
                var suggestions = proposed.Select(x => new ProductKnowledgeSuggestion(x.Key, x.Value, x.Evidence, eligible[x.Key].Revision)).ToArray();
                if (!await repository.SaveSuggestions(id, product.UpdatedAt, suggestions, actor, ct)) return Results.Conflict(new { error = "اطلاعات محصول هم‌زمان تغییر کرده است؛ دوباره تلاش کنید." });
                return Results.Ok(await service.Get(id, ct));
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex) when (ex is ProductAiAnalysisException or HttpRequestException or TaskCanceledException or IOException or System.Security.Cryptography.CryptographicException) { return Results.Problem("تحلیل محصول در دسترس نیست؛ تنظیمات هوش مصنوعی و اتصال را بررسی کنید.", statusCode: 503); }
        }).RequireAuthorization(policy => policy.RequireRole(AppRoles.Owner, AppRoles.Admin));
        products.MapPut("/{id:guid}/knowledge/{key}", async (Guid id, string key, ProductKnowledgeInput input, ClaimsPrincipal principal, ProductKnowledgeService service, CancellationToken ct) => {
            if (ProductKnowledgeService.Validate(input) is { } error) return Results.BadRequest(new { error });
            var actor = principal.FindFirstValue(ClaimTypes.NameIdentifier);
            if (string.IsNullOrEmpty(actor)) return Results.Unauthorized();
            return await service.Save(id, key, input, actor, ct) is { } field ? Results.Ok(field) : Results.Conflict(new { error = "محصول یا مشخصه پیدا نشد یا نسخه اطلاعات تغییر کرده است؛ اطلاعات را دوباره دریافت کنید." });
        }).RequireAuthorization(policy => policy.RequireRole(AppRoles.Owner, AppRoles.Admin));
        products.MapPost("/", async (ProductInput input, CatalogCommands commands, CancellationToken ct) => CatalogCommands.Validate(input) is { } error ? Results.BadRequest(new { error }) : Results.Ok(await commands.CreateProduct(input, ct))).RequireAuthorization(policy => policy.RequireRole(AppRoles.Owner, AppRoles.Admin));
        products.MapPut("/{id:guid}", async (Guid id, ProductInput input, CatalogCommands commands, CancellationToken ct) =>
        {
            if (CatalogCommands.Validate(input) is { } error) return Results.BadRequest(new { error });
            if (input.ExpectedUpdatedAt is null || input.ExpectedUpdatedAt == default) return Results.BadRequest(new { error = "نسخه محصول برای ویرایش الزامی است؛ فهرست را تازه کنید." });
            return await commands.UpdateProduct(id, input, ct) is { } item ? Results.Ok(item) : Results.Conflict(new { error = "محصول هم‌زمان تغییر کرده یا وضعیت آن اجازه ویرایش نمی‌دهد؛ فهرست را تازه کنید." });
        }).RequireAuthorization(policy => policy.RequireRole(AppRoles.Owner, AppRoles.Admin));
        products.MapPost("/{id:guid}/status", async (Guid id, ProductStatusChange input, CatalogCommands commands, CancellationToken ct) => {
            if (string.IsNullOrWhiteSpace(input.Action) || input.Action.Length > 20 || input.ExpectedUpdatedAt == default) return Results.BadRequest(new { error = "درخواست تغییر وضعیت معتبر نیست." });
            var item = await commands.ChangeProductStatus(id, input, ct);
            return item is null ? Results.Conflict(new { error = "وضعیت محصول تغییر کرده یا این جابه‌جایی مجاز نیست؛ اطلاعات را تازه کنید." }) : Results.Ok(item);
        }).RequireAuthorization(policy => policy.RequireRole(AppRoles.Owner, AppRoles.Admin));
        products.MapDelete("/{id:guid}", async (Guid id, CatalogCommands commands, CancellationToken ct) => await commands.DeleteProduct(id, ct) ? Results.NoContent() : Results.NotFound()).RequireAuthorization(policy => policy.RequireRole(AppRoles.Owner, AppRoles.Admin));

        var organizations = app.MapGroup("/api/v1/organizations").RequireAuthorization();
        organizations.MapPost("/{id:guid}/ai-analysis-preview", OrganizationAiPreviewEndpoint.Handle).RequireAuthorization(policy => policy.RequireRole(AppRoles.Owner, AppRoles.Admin));
        organizations.MapPost("/{id:guid}/refresh-from-source", OrganizationRefreshEndpoint.Handle).RequireAuthorization(policy => policy.RequireRole(AppRoles.Owner, AppRoles.Admin));
        organizations.MapGet("/{id:guid}/phones", OrganizationPhoneEndpoints.List);
        organizations.MapGet("/{id:guid}/duplicate-candidates", OrganizationDuplicateCandidatesEndpoint.List);
        organizations.MapPost("/{id:guid}/merge", OrganizationDuplicateCandidatesEndpoint.Merge).RequireAuthorization(policy => policy.RequireRole(AppRoles.Owner, AppRoles.Admin));
        organizations.MapGet("/", async (CatalogQueries queries, CancellationToken ct) => Results.Ok(await queries.Organizations(ct)));
        organizations.MapGet("/{id:guid}", async (Guid id, CatalogQueries queries, CancellationToken ct) => await queries.Organization(id, ct) is { } item ? Results.Ok(item) : Results.NotFound());
        organizations.MapPost("/", async (OrganizationInput input, CatalogCommands commands, CancellationToken ct) => CatalogCommands.Validate(input) is { } error ? Results.BadRequest(new { error }) : input.CategoryId is { } categoryId && !await commands.CategoryExists(categoryId, ct) ? Results.BadRequest(new { error = "دسته‌بندی یافت نشد." }) : Results.Ok(await commands.CreateOrganization(input, ct))).RequireAuthorization(policy => policy.RequireRole(AppRoles.Owner, AppRoles.Admin, AppRoles.Sales));
        organizations.MapPut("/{id:guid}", async (Guid id, OrganizationInput input, CatalogCommands commands, CancellationToken ct) => CatalogCommands.Validate(input) is { } error ? Results.BadRequest(new { error }) : input.CategoryId is { } categoryId && !await commands.CategoryExists(categoryId, ct) ? Results.BadRequest(new { error = "دسته‌بندی یافت نشد." }) : await commands.UpdateOrganization(id, input, ct) is { } item ? Results.Ok(item) : Results.NotFound()).RequireAuthorization(policy => policy.RequireRole(AppRoles.Owner, AppRoles.Admin, AppRoles.Sales));
        organizations.MapDelete("/{id:guid}", async (Guid id, CatalogCommands commands, CancellationToken ct) => await commands.DeleteOrganization(id, ct) ? Results.NoContent() : Results.NotFound()).RequireAuthorization(policy => policy.RequireRole(AppRoles.Owner, AppRoles.Admin));
    }
}
