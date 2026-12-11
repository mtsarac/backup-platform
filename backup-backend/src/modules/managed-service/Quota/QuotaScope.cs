using System.Text.Json;
using BackupPlatform.Domain.Storage;

namespace BackupPlatform.ManagedService.Quota;

public enum QuotaScopeKind
{
    All = 1,
    ProviderType = 2,
    OwnershipType = 3,
    QuotaScope = 4,
    StorageConnection = 5
}

public readonly record struct ReplicaStorageFacts(string ProviderType, StorageOwnership Ownership, string QuotaScope, Guid ConnectionId);

public sealed record QuotaScopeSelector(QuotaScopeKind Kind, IReadOnlyList<string> Values);

public sealed class QuotaScopeRule : IEquatable<QuotaScopeRule>
{
    public const int MaximumSelectors = 8;
    public const int MaximumValuesPerSelector = 32;
    public const string Field = "includedStorageScopes";

    private readonly string _json;

    private QuotaScopeRule(IReadOnlyList<QuotaScopeSelector> selectors, string json)
    {
        Selectors = selectors;
        _json = json;
    }

    public static QuotaScopeRule All { get; } = Create([new QuotaScopeSelector(QuotaScopeKind.All, [])]);

    public IReadOnlyList<QuotaScopeSelector> Selectors { get; }

    public bool IncludesEverything => Selectors.Any(selector => selector.Kind == QuotaScopeKind.All);

    public bool Matches(ReplicaStorageFacts replica)
    {
        foreach (var selector in Selectors)
        {
            var matched = selector.Kind switch
            {
                QuotaScopeKind.All => true,
                QuotaScopeKind.ProviderType => selector.Values.Contains(replica.ProviderType, StringComparer.Ordinal),
                QuotaScopeKind.OwnershipType => selector.Values.Contains(replica.Ownership.ToString(), StringComparer.Ordinal),
                QuotaScopeKind.QuotaScope => selector.Values.Contains(replica.QuotaScope, StringComparer.Ordinal),
                QuotaScopeKind.StorageConnection => selector.Values.Contains(replica.ConnectionId.ToString("D"), StringComparer.Ordinal),
                _ => false
            };
            if (matched)
            {
                return true;
            }
        }
        return false;
    }

    public static QuotaScopeRule Create(IEnumerable<QuotaScopeSelector>? selectors)
    {
        var list = selectors?.ToList() ?? [];
        if (list.Count == 0)
        {
            throw new InvalidManagedServiceRequestException(Field, "required");
        }
        if (list.Count > MaximumSelectors)
        {
            throw new InvalidManagedServiceRequestException(Field, "too_many");
        }
        var canonical = new List<QuotaScopeSelector>();
        foreach (var selector in list)
        {
            if (selector is null || !Enum.IsDefined(selector.Kind))
            {
                throw new InvalidManagedServiceRequestException(Field, "unsupported_scope_kind");
            }
            var values = (selector.Values ?? []).Select(value => value?.Trim() ?? string.Empty).Where(value => value.Length > 0).Distinct(StringComparer.Ordinal).ToList();
            switch (selector.Kind)
            {
                case QuotaScopeKind.All:
                    if (values.Count != 0)
                    {
                        throw new InvalidManagedServiceRequestException(Field, "unexpected_values");
                    }
                    break;
                case QuotaScopeKind.ProviderType:
                    values = values.Select(value => value.ToLowerInvariant()).Distinct(StringComparer.Ordinal).ToList();
                    if (values.Count == 0 || values.Count > MaximumValuesPerSelector || !values.All(IsProviderKey))
                    {
                        throw new InvalidManagedServiceRequestException(Field, "invalid_value");
                    }
                    break;
                case QuotaScopeKind.OwnershipType:
                    values = values.Select(CanonicalOwnership).Distinct(StringComparer.Ordinal).ToList();
                    if (values.Count == 0 || values.Any(value => value.Length == 0))
                    {
                        throw new InvalidManagedServiceRequestException(Field, "invalid_value");
                    }
                    break;
                case QuotaScopeKind.QuotaScope:
                    values = values.Select(value => value.ToLowerInvariant()).Distinct(StringComparer.Ordinal).ToList();
                    if (values.Count == 0 || values.Count > MaximumValuesPerSelector || !values.All(StorageQuotaScopes.IsValid))
                    {
                        throw new InvalidManagedServiceRequestException(Field, "invalid_value");
                    }
                    break;
                case QuotaScopeKind.StorageConnection:
                    values = values.Select(CanonicalConnectionId).Distinct(StringComparer.Ordinal).ToList();
                    if (values.Count == 0 || values.Count > MaximumValuesPerSelector || values.Any(value => value.Length == 0))
                    {
                        throw new InvalidManagedServiceRequestException(Field, "invalid_value");
                    }
                    break;
            }
            values.Sort(StringComparer.Ordinal);
            canonical.Add(new QuotaScopeSelector(selector.Kind, values));
        }
        if (canonical.Any(selector => selector.Kind == QuotaScopeKind.All))
        {
            canonical = [new QuotaScopeSelector(QuotaScopeKind.All, [])];
        }
        else
        {
            canonical = canonical.GroupBy(selector => selector.Kind)
                .Select(group => new QuotaScopeSelector(group.Key, group.SelectMany(selector => selector.Values).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList()))
                .OrderBy(selector => selector.Kind).ToList();
        }
        return new QuotaScopeRule(canonical, Serialize(canonical));
    }

    public static QuotaScopeRule FromJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            throw new InvalidManagedServiceRequestException(Field, "required");
        }
        try
        {
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 8 });
            if (document.RootElement.ValueKind != JsonValueKind.Array)
            {
                throw new InvalidManagedServiceRequestException(Field, "invalid_value");
            }
            var selectors = new List<QuotaScopeSelector>();
            foreach (var element in document.RootElement.EnumerateArray())
            {
                if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty("kind", out var kind) || kind.ValueKind != JsonValueKind.String)
                {
                    throw new InvalidManagedServiceRequestException(Field, "invalid_value");
                }
                var parsed = ParseKind(kind.GetString());
                var values = new List<string>();
                if (element.TryGetProperty("values", out var array))
                {
                    if (array.ValueKind != JsonValueKind.Array || array.EnumerateArray().Any(value => value.ValueKind != JsonValueKind.String))
                    {
                        throw new InvalidManagedServiceRequestException(Field, "invalid_value");
                    }
                    values.AddRange(array.EnumerateArray().Select(value => value.GetString()!));
                }
                selectors.Add(new QuotaScopeSelector(parsed, values));
            }
            return Create(selectors);
        }
        catch (JsonException)
        {
            throw new InvalidManagedServiceRequestException(Field, "invalid_value");
        }
    }

    public string ToJson() => _json;

    public static string KindName(QuotaScopeKind kind) => kind switch
    {
        QuotaScopeKind.All => "all",
        QuotaScopeKind.ProviderType => "providerType",
        QuotaScopeKind.OwnershipType => "ownershipType",
        QuotaScopeKind.QuotaScope => "quotaScope",
        QuotaScopeKind.StorageConnection => "storageConnection",
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };

    public static QuotaScopeKind ParseKind(string? name) => name switch
    {
        "all" => QuotaScopeKind.All,
        "providerType" => QuotaScopeKind.ProviderType,
        "ownershipType" => QuotaScopeKind.OwnershipType,
        "quotaScope" => QuotaScopeKind.QuotaScope,
        "storageConnection" => QuotaScopeKind.StorageConnection,
        _ => throw new InvalidManagedServiceRequestException(Field, "unsupported_scope_kind")
    };

    public bool Equals(QuotaScopeRule? other) => other is not null && string.Equals(_json, other._json, StringComparison.Ordinal);

    public override bool Equals(object? obj) => Equals(obj as QuotaScopeRule);

    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(_json);

    public override string ToString() => _json;

    private static string Serialize(IReadOnlyList<QuotaScopeSelector> selectors) => JsonSerializer.Serialize(selectors.Select(selector =>
        selector.Kind == QuotaScopeKind.All
            ? (object)new { kind = KindName(selector.Kind) }
            : new { kind = KindName(selector.Kind), values = selector.Values }));

    private static bool IsProviderKey(string value) =>
        value.Length is >= 1 and <= 64 && value.All(character => character is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '.' or '_' or '-') && value[0] is not ('.' or '_' or '-');

    private static string CanonicalOwnership(string value) =>
        Enum.GetNames<StorageOwnership>().FirstOrDefault(name => string.Equals(name, value, StringComparison.OrdinalIgnoreCase)) ?? string.Empty;

    private static string CanonicalConnectionId(string value) =>
        Guid.TryParseExact(value, "D", out var id) && id != Guid.Empty ? id.ToString("D") : string.Empty;
}
