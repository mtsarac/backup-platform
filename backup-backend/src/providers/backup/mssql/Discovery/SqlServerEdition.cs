namespace BackupPlatform.BackupProviders.MSSQL.Discovery;

public enum SqlServerEngineEdition
{
    Unknown = 0,
    Personal = 1,
    Standard = 2,
    Enterprise = 3,
    Express = 4,
    AzureSqlDatabase = 5,
    AzureSynapseDedicatedPool = 6,
    AzureSqlManagedInstance = 8,
    AzureSqlEdge = 9,
    AzureSynapseServerless = 11
}

public enum SqlServerEditionFamily
{
    Unknown = 0,
    Enterprise,
    Standard,
    Web,
    BusinessIntelligence,
    Developer,
    Express,
    Evaluation,
    Personal,
    Azure
}

public readonly record struct SqlServerEdition(
    string? Text,
    SqlServerEditionFamily Family,
    SqlServerEngineEdition Engine,
    int? RawEngineEdition)
{
    public static SqlServerEdition FromServerProperties(string? editionText, int? engineEdition)
    {
        var text = string.IsNullOrWhiteSpace(editionText) ? null : editionText.Trim();
        var engine = engineEdition is { } raw && Enum.IsDefined((SqlServerEngineEdition)raw) && raw != 0
            ? (SqlServerEngineEdition)raw
            : SqlServerEngineEdition.Unknown;
        return new SqlServerEdition(text, ParseFamily(text), engine, engineEdition);
    }

    private static readonly (string Fragment, SqlServerEditionFamily Family)[] FamilyFragments =
    [
        ("Azure", SqlServerEditionFamily.Azure),
        ("Business Intelligence", SqlServerEditionFamily.BusinessIntelligence),
        ("Enterprise", SqlServerEditionFamily.Enterprise),
        ("Developer", SqlServerEditionFamily.Developer),
        ("Standard", SqlServerEditionFamily.Standard),
        ("Web", SqlServerEditionFamily.Web),
        ("Express", SqlServerEditionFamily.Express),
        ("Evaluation", SqlServerEditionFamily.Evaluation),
        ("Personal", SqlServerEditionFamily.Personal),
        ("Desktop", SqlServerEditionFamily.Personal)
    ];

    private static SqlServerEditionFamily ParseFamily(string? text)
    {
        if (text is null)
        {
            return SqlServerEditionFamily.Unknown;
        }

        foreach (var (fragment, family) in FamilyFragments)
        {
            if (text.Contains(fragment, StringComparison.OrdinalIgnoreCase))
            {
                return family;
            }
        }

        return SqlServerEditionFamily.Unknown;
    }
}
