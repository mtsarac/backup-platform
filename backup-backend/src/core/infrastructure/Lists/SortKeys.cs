using System.Linq.Expressions;

namespace BackupPlatform.Infrastructure.Lists;

public static class SortKeys
{
    private const string NumberPad = "000000000000";

    public static Expression<Func<TEntity, int>> Rank<TEntity, TKey>(Expression<Func<TEntity, TKey>> key, IReadOnlyList<TKey> displayOrder)
    {
        Expression rank = Expression.Constant(displayOrder.Count);
        for (var index = displayOrder.Count - 1; index >= 0; index--)
        {
            rank = Expression.Condition(
                Expression.Equal(key.Body, Expression.Constant(displayOrder[index], typeof(TKey))), Expression.Constant(index), rank);
        }
        return Expression.Lambda<Func<TEntity, int>>(rank, key.Parameters);
    }

    public static Expression<Func<TEntity, string?>> Label<TEntity>(Expression<Func<TEntity, string?>> key, IReadOnlyDictionary<string, string> labels)
    {
        var label = key.Body;
        foreach (var (stored, text) in labels)
        {
            label = Expression.Condition(Expression.Equal(key.Body, Expression.Constant(stored, typeof(string))), Expression.Constant(text, typeof(string)), label);
        }
        return Expression.Lambda<Func<TEntity, string?>>(label, key.Parameters);
    }

    public static Expression<Func<TEntity, string?>> Natural<TEntity>(Expression<Func<TEntity, string?>> key)
    {
        var replace = typeof(TextFold).GetMethod(nameof(TextFold.RegexpReplace))!;
        var global = Expression.Constant("g");
        var padded = Expression.Call(replace, key.Body, Expression.Constant(@"(?<!\d)(?=\d)"), Expression.Constant(NumberPad), global);
        var trimmed = Expression.Call(replace, padded, Expression.Constant(@"\d(?=\d{" + NumberPad.Length + "})"), Expression.Constant(""), global);
        return Expression.Lambda<Func<TEntity, string?>>(Expression.Call(trimmed, nameof(string.ToLower), null), key.Parameters);
    }
}
