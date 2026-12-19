using Application;
using Domain;
using Microsoft.EntityFrameworkCore;

namespace Infrastrcuture;

public sealed class ProductKnowledgeRepository(EllamDbContext db) : IProductKnowledgeRepository
{
    public Task<ProductKind?> ProductKind(Guid id, CancellationToken ct) => db.Products.AsNoTracking().Where(x => x.Id == id).Select(x => (ProductKind?)x.Kind).SingleOrDefaultAsync(ct);
    public async Task<IReadOnlyList<ProductKnowledge>> List(Guid id, CancellationToken ct) => await db.Set<ProductKnowledge>().AsNoTracking().Where(x => x.ProductId == id).ToListAsync(ct);
    public async Task<IReadOnlyList<ProductQuestion>> ListQuestions(Guid id, CancellationToken ct) => await db.Set<ProductQuestion>().AsNoTracking().Where(x => x.ProductId == id).OrderBy(x => x.CreatedAt).ThenBy(x => x.Id).ToListAsync(ct);
    public async Task<bool> DeleteQuestion(Guid productId, Guid questionId, int revision, CancellationToken ct)
    {
        if (revision < 0) return false;
        await using var tx = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, ct);
        var question = await db.Set<ProductQuestion>().FromSqlInterpolated($"SELECT * FROM [ProductQuestion] WITH (UPDLOCK, HOLDLOCK) WHERE [ProductId] = {productId} AND [Id] = {questionId}").SingleOrDefaultAsync(ct);
        if (question is null) return false;
        var key = "ai_" + questionId.ToString("N");
        var fact = await db.Set<ProductKnowledge>().SingleOrDefaultAsync(x => x.ProductId == productId && x.Key == key, ct);
        if ((fact?.Revision ?? 0) != revision) return false;
        if (fact is not null) db.Remove(fact);
        db.Remove(question);
        try { await db.SaveChangesAsync(ct); await tx.CommitAsync(ct); return true; }
        catch (DbUpdateConcurrencyException) { return false; }
        catch (DbUpdateException ex) when (ex.InnerException is Microsoft.Data.SqlClient.SqlException sql && sql.Number is 547 or 1205) { return false; }
    }
    public async Task<bool> AddQuestions(Guid id, DateTimeOffset expectedUpdatedAt, IReadOnlyList<string> questions, CancellationToken ct)
    {
        if (questions.Count is < 1 or > 10 || questions.Any(q => string.IsNullOrWhiteSpace(q) || q.Length > 500)) return false;
        await using var tx = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, ct);
        var product = await db.Products.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
        if (product is null || product.UpdatedAt != expectedUpdatedAt) return false;
        var existing = await db.Set<ProductQuestion>().Where(x => x.ProductId == id).Select(x => x.Question).ToListAsync(ct);
        var additions = questions.Select(x => x.Trim()).Distinct(StringComparer.Ordinal).Where(x => !existing.Contains(x, StringComparer.Ordinal)).ToArray();
        if (existing.Count + additions.Length > 100) return false;
        db.AddRange(additions.Select(q => new ProductQuestion { ProductId = id, Question = q }));
        try { await db.SaveChangesAsync(ct); await tx.CommitAsync(ct); return true; }
        catch (DbUpdateException ex) when (ex.InnerException is Microsoft.Data.SqlClient.SqlException sql && sql.Number is 547 or 1205) { return false; }
    }
    public async Task<ProductKnowledge?> SaveUserFact(Guid id, string key, string value, int revision, string actor, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, ct);
        if (key.StartsWith("ai_", StringComparison.Ordinal)) {
            if (!Guid.TryParseExact(key[3..], "N", out var questionId)) return null;
            var questionExists = await db.Set<ProductQuestion>().FromSqlInterpolated($"SELECT * FROM [ProductQuestion] WITH (UPDLOCK, HOLDLOCK) WHERE [ProductId] = {id} AND [Id] = {questionId}").AnyAsync(ct);
            if (!questionExists) return null;
        }
        var item = await db.Set<ProductKnowledge>().FromSqlInterpolated($"SELECT * FROM [ProductKnowledge] WITH (UPDLOCK, HOLDLOCK) WHERE [ProductId] = {id} AND [Key] = {key}").SingleOrDefaultAsync(ct);
        if (item is null)
        {
            if (revision != 0) return null;
            item = new ProductKnowledge { ProductId = id, Key = key, Value = value, UpdatedBy = actor };
            db.Add(item);
        }
        else
        {
            if (item.Revision != revision) return null;
            item.Value = value; item.Source = "User"; item.SourceDetail = ""; item.Status = "Confirmed"; item.UpdatedBy = actor; item.UpdatedAt = DateTimeOffset.UtcNow; item.Revision++;
        }
        try { await db.SaveChangesAsync(ct); await tx.CommitAsync(ct); return item; }
        catch (DbUpdateConcurrencyException) { return null; }
        catch (DbUpdateException ex) when (ex.InnerException is Microsoft.Data.SqlClient.SqlException sql && sql.Number is 2601 or 2627 or 547) { return null; }
    }
    public async Task<bool> SaveSuggestions(Guid productId, DateTimeOffset expectedProductUpdatedAt, IReadOnlyList<ProductKnowledgeSuggestion> suggestions, string actor, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(actor) || actor.Length > 450 || suggestions.Count > 20 || suggestions.Any(x => string.IsNullOrWhiteSpace(x.Key) || string.IsNullOrWhiteSpace(x.Value) || x.Value.Trim().Length > 4000 || string.IsNullOrWhiteSpace(x.SourceDetail) || x.SourceDetail.Trim().Length > 1000 || x.Revision < 0) || suggestions.Select(x => x.Key).Distinct(StringComparer.Ordinal).Count() != suggestions.Count) return false;
        await using var tx = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, ct);
        var product = await db.Products.AsNoTracking().SingleOrDefaultAsync(x => x.Id == productId, ct);
        if (product is null || product.UpdatedAt != expectedProductUpdatedAt) return false;
        var definitions = ProductKnowledgeService.Definitions(product.Kind).Select(x => x.Key).ToHashSet(StringComparer.Ordinal);
        if (suggestions.Any(x => !definitions.Contains(x.Key))) return false;
        var keys = suggestions.Select(x => x.Key).ToArray();
        var existing = await db.Set<ProductKnowledge>().Where(x => x.ProductId == productId && keys.Contains(x.Key)).ToListAsync(ct);
        foreach (var suggestion in suggestions)
        {
            var item = existing.FirstOrDefault(x => x.Key == suggestion.Key);
            if (item is null)
            {
                if (suggestion.Revision != 0) return false;
                item = new ProductKnowledge { ProductId = productId, Key = suggestion.Key };
                db.Add(item);
            }
            else
            {
                if (item.Revision != suggestion.Revision || item.Status == "Confirmed") return false;
                item.Revision++;
            }
            item.Value = suggestion.Value.Trim(); item.Source = "AI"; item.SourceDetail = suggestion.SourceDetail.Trim(); item.Status = "Suggested"; item.UpdatedBy = actor; item.UpdatedAt = DateTimeOffset.UtcNow;
        }
        try { await db.SaveChangesAsync(ct); await tx.CommitAsync(ct); return true; }
        catch (DbUpdateConcurrencyException) { return false; }
        catch (DbUpdateException ex) when (ex.InnerException is Microsoft.Data.SqlClient.SqlException sql && sql.Number is 2601 or 2627 or 547 or 1205) { return false; }
    }
}
