using Domain;

namespace Application;

public sealed record ProductKnowledgeDefinition(string Key, string Label, string Question);
public sealed record ProductKnowledgeField(string Key, string Label, string Question, string? Value, string? Source, string Status, int Revision, string? SourceDetail, DateTimeOffset? UpdatedAt);
public sealed record ProductKnowledgeView(Guid ProductId, IReadOnlyList<ProductKnowledgeField> Fields);
public sealed record ProductKnowledgeInput(string? Value, int Revision);
public sealed record ProductKnowledgeSuggestion(string Key, string Value, string SourceDetail, int Revision);

public interface IProductKnowledgeRepository
{
    Task<ProductKind?> ProductKind(Guid productId, CancellationToken ct);
    Task<IReadOnlyList<ProductKnowledge>> List(Guid productId, CancellationToken ct);
    Task<IReadOnlyList<ProductQuestion>> ListQuestions(Guid productId, CancellationToken ct);
    Task<bool> AddQuestions(Guid productId, DateTimeOffset expectedUpdatedAt, IReadOnlyList<string> questions, CancellationToken ct);
    Task<bool> DeleteQuestion(Guid productId, Guid questionId, int revision, CancellationToken ct);
    Task<ProductKnowledge?> SaveUserFact(Guid productId, string key, string value, int revision, string actor, CancellationToken ct);
    Task<bool> SaveSuggestions(Guid productId, DateTimeOffset expectedProductUpdatedAt, IReadOnlyList<ProductKnowledgeSuggestion> suggestions, string actor, CancellationToken ct);
}

public sealed class ProductKnowledgeService(IProductKnowledgeRepository repository)
{
    public static IReadOnlyList<ProductKnowledgeDefinition> Definitions(ProductKind kind)
    {
        var fields = new List<ProductKnowledgeDefinition> {
            new("features", "مشخصات و قابلیت‌ها", "این محصول چه مشخصات و قابلیت‌هایی دارد؟"),
            new("audience", "کاربرد و مشتری هدف", "این محصول برای چه کاربردها و مشتریانی مناسب است؟"),
            new("price", "قیمت و واحد پول", "قیمت، واحد پول و مدت اعتبار آن چیست؟"),
            new("sales_terms", "شرایط فروش و هزینه‌های اضافی", "چه هزینه‌ها و شرایطی مانند نصب یا اشتراک وجود دارد؟"),
            new("availability", "موجودی و تحویل", "وضعیت موجودی و شرایط تحویل چگونه است؟"),
            new("warranty", "گارانتی", "مدت و شرایط گارانتی چیست؟"),
            new("support", "پشتیبانی", "چه خدمات و شرایط پشتیبانی ارائه می‌شود؟"),
            new("documents", "مستندات و منبع", "کاتالوگ، راهنما یا منبع معتبر محصول چیست؟")
        };
        if (kind == ProductKind.Service) fields.Add(new("service_scope", "محدوده خدمت", "محدوده و شرایط ارائه خدمت چیست؟"));
        if (kind == ProductKind.Digital) fields.Add(new("requirements", "پیش‌نیازها", "پیش‌نیازها و سازگاری محصول دیجیتال چیست؟"));
        return fields;
    }
    public async Task<ProductKnowledgeView?> Get(Guid id, CancellationToken ct)
    {
        var kind = await repository.ProductKind(id, ct);
        if (kind is null) return null;
        var facts = (await repository.List(id, ct)).ToDictionary(x => x.Key, StringComparer.Ordinal);
        var generated = await repository.ListQuestions(id, ct);
        var definitions = Definitions(kind.Value).Concat(generated.Select(q => new ProductKnowledgeDefinition("ai_" + q.Id.ToString("N"), "سؤال پیشنهادی هوش مصنوعی", q.Question)));
        return new(id, definitions.Select(d => facts.TryGetValue(d.Key, out var f)
            ? new ProductKnowledgeField(d.Key, d.Label, d.Question, f.Value, f.Source, f.Status, f.Revision, f.SourceDetail, f.UpdatedAt)
            : new ProductKnowledgeField(d.Key, d.Label, d.Question, null, null, "Missing", 0, null, null)).ToArray());
    }
    public async Task<ProductKnowledgeField?> Save(Guid id, string key, ProductKnowledgeInput input, string actor, CancellationToken ct)
    {
        var kind = await repository.ProductKind(id, ct);
        var definition = kind is null ? null : Definitions(kind.Value).FirstOrDefault(x => x.Key == key);
        if (definition is null && kind is not null && key.StartsWith("ai_", StringComparison.Ordinal) && Guid.TryParseExact(key[3..], "N", out var questionId)) {
            var question = (await repository.ListQuestions(id, ct)).FirstOrDefault(x => x.Id == questionId);
            if (question is not null) definition = new(key, "سؤال پیشنهادی هوش مصنوعی", question.Question);
        }
        if (definition is null) return null;
        var item = await repository.SaveUserFact(id, key, input.Value!.Trim(), input.Revision, actor, ct);
        return item is null ? null : new(item.Key, definition.Label, definition.Question, item.Value, item.Source, item.Status, item.Revision, item.SourceDetail, item.UpdatedAt);
    }
    public static string? Validate(ProductKnowledgeInput input) => input.Revision < 0 || string.IsNullOrWhiteSpace(input.Value) || input.Value.Trim().Length > 4000 ? "پاسخ و نسخه معتبر لازم است؛ پاسخ حداکثر ۴۰۰۰ نویسه باشد." : null;
}
