namespace Application;

public sealed record PageResult<T>(IReadOnlyList<T> Items, int Total, int Page, int PageSize);
public interface IPagedLists
{
    Task<object?> Get(string resource, int page, int pageSize, string search, CancellationToken ct);
    Task<object> Organizations(int page, int pageSize, string search, Guid? categoryId, Guid? sourceId, string? province, string? city, DateTimeOffset? from, DateTimeOffset? toExclusive, CancellationToken ct);
}
