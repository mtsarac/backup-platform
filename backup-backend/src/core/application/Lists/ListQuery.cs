using System.Globalization;
using System.Numerics;

namespace BackupPlatform.Application.Lists;

public enum SortDirection { Asc, Desc }

public sealed record ListQuery(
    int Page = 1, int PageSize = ListQuery.DefaultPageSize, string? Search = null, string? SortField = null, SortDirection? Direction = null)
{
    public const int DefaultPageSize = 25;
    public const int MaxPageSize = 100;
    public const int MaxPage = 1_000_000;

    public int Skip => checked((Page - 1) * PageSize);

    public static long? ParsePage(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        if (!BigInteger.TryParse(raw, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number)) throw new InvalidListQueryException("page");
        return (long)BigInteger.Clamp(number, long.MinValue, long.MaxValue);
    }

    public static ListQuery Parse(long? page, int? pageSize, string? search, string? sort, string? dir)
    {
        var size = pageSize ?? DefaultPageSize;
        if ((page ?? 1) < 1) throw new InvalidListQueryException("page");
        var p = (int)Math.Min(page ?? 1, MaxPage);
        if (size is < 1 or > MaxPageSize) throw new InvalidListQueryException("pageSize");
        SortDirection? direction = null;
        if (!string.IsNullOrEmpty(dir))
        {
            direction = dir.ToLowerInvariant() switch
            {
                "asc" => SortDirection.Asc,
                "desc" => SortDirection.Desc,
                _ => throw new InvalidListQueryException("dir")
            };
        }
        return new ListQuery(p, size, string.IsNullOrWhiteSpace(search) ? null : search.Trim(), string.IsNullOrEmpty(sort) ? null : sort, direction);
    }
}

public sealed class InvalidListQueryException(string field) : Exception($"Invalid list query parameter '{field}'.")
{
    public string Field { get; } = field;
}
