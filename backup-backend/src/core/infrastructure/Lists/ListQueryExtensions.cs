using System.Linq.Expressions;
using BackupPlatform.Application.Lists;
using BackupPlatform.Application.Platform;
using Microsoft.EntityFrameworkCore;

namespace BackupPlatform.Infrastructure.Lists;

public sealed class SortMap<TEntity>
{
    private readonly Dictionary<string, (SortDirection Default, Func<IQueryable<TEntity>, SortDirection, IOrderedQueryable<TEntity>> Order)> _fields = new(StringComparer.Ordinal);

    public static SortMap<TEntity> Create() => new();

    public SortMap<TEntity> Text(string field, Expression<Func<TEntity, string?>> key)
    {
        var lowered = Expression.Lambda<Func<TEntity, string?>>(Expression.Call(key.Body, nameof(string.ToLower), null), key.Parameters);
        return Add(field, SortDirection.Asc, key, lowered);
    }

    public SortMap<TEntity> Natural(string field, Expression<Func<TEntity, string?>> key) => Add(field, SortDirection.Asc, key, SortKeys.Natural(key));

    public SortMap<TEntity> Ordinal<TKey>(string field, Expression<Func<TEntity, TKey>> key, params TKey[] displayOrder) =>
        Add(field, SortDirection.Asc, key, SortKeys.Rank(key, displayOrder));

    public SortMap<TEntity> Value<TKey>(string field, Expression<Func<TEntity, TKey>> key) => Add(field, SortDirection.Asc, key, key);

    public SortMap<TEntity> Date<TKey>(string field, Expression<Func<TEntity, TKey>> key) => Add(field, SortDirection.Desc, key, key);

    internal IOrderedQueryable<TEntity> Apply(IQueryable<TEntity> query, string field, SortDirection? direction)
    {
        if (!_fields.TryGetValue(field, out var entry)) throw new InvalidListQueryException("sort");
        return entry.Order(query, direction ?? entry.Default);
    }

    private SortMap<TEntity> Add<TKey, TOrder>(string field, SortDirection defaultDirection, Expression<Func<TEntity, TKey>> key, Expression<Func<TEntity, TOrder>> order)
    {
        var nullable = !typeof(TKey).IsValueType || Nullable.GetUnderlyingType(typeof(TKey)) is not null;
        var isNull = nullable ? Expression.Lambda<Func<TEntity, bool>>(Expression.Equal(key.Body, Expression.Constant(null, typeof(TKey))), key.Parameters) : null;
        _fields.Add(field, (defaultDirection, (query, direction) =>
        {
            var ordered = isNull is null ? null : query.OrderBy(isNull);
            return direction == SortDirection.Asc
                ? ordered is null ? query.OrderBy(order) : ordered.ThenBy(order)
                : ordered is null ? query.OrderByDescending(order) : ordered.ThenByDescending(order);
        }));
        return this;
    }
}

public static class ListQueryExtensions
{
    public static IOrderedQueryable<TEntity> ApplySort<TEntity, TUnique>(
        this IQueryable<TEntity> source, SortMap<TEntity> map, ListQuery query, string defaultField, Expression<Func<TEntity, TUnique>> tiebreaker) =>
        map.Apply(source, query.SortField ?? defaultField, query.Direction).ThenBy(tiebreaker);

    public static IQueryable<TEntity> ApplySearch<TEntity>(this IQueryable<TEntity> source, ListQuery query, params Expression<Func<TEntity, string?>>[] columns) =>
        source.ApplySearchOr(query, null, columns);

    public static IQueryable<TEntity> ApplySearchOr<TEntity>(
        this IQueryable<TEntity> source, ListQuery query, Expression<Func<TEntity, bool>>? alsoMatches, params Expression<Func<TEntity, string?>>[] columns)
    {
        if (query.Search is null) return source;
        var parameter = Expression.Parameter(typeof(TEntity), "row");
        var term = Expression.Property(Expression.Constant(new SearchTerm(TextFold.Fold(query.Search))), nameof(SearchTerm.Value));
        var match = columns
            .Select(column => (Expression)Expression.Call(
                Expression.Call(Expression.Call(
                    typeof(TextFold).GetMethod(nameof(TextFold.Translate))!,
                    new Rebind(column.Parameters[0], parameter).Visit(column.Body), Expression.Constant(TextFold.From), Expression.Constant(TextFold.To)),
                    nameof(string.ToLower), null),
                nameof(string.Contains), null, term))
            .Aggregate(Expression.OrElse);
        if (alsoMatches is not null) match = Expression.OrElse(match, new Rebind(alsoMatches.Parameters[0], parameter).Visit(alsoMatches.Body));
        return source.Where(Expression.Lambda<Func<TEntity, bool>>(match, parameter));
    }

    public static async Task<PagedResult<TEntity>> ToPagedResultAsync<TEntity>(this IQueryable<TEntity> source, ListQuery query, CancellationToken cancellationToken)
    {
        var total = await source.LongCountAsync(cancellationToken);
        var items = await source.Skip(query.Skip).Take(query.PageSize).ToListAsync(cancellationToken);
        return new PagedResult<TEntity>(items, total, query.Page, query.PageSize);
    }

    private sealed record SearchTerm(string Value);

    private sealed class Rebind(ParameterExpression from, ParameterExpression to) : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node) => node == from ? to : node;
    }
}
