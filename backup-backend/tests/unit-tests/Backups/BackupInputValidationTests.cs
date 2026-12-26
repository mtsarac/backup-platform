using System.Text.Json;
using BackupPlatform.Application.Backups;
using BackupPlatform.Contracts.Backups;

namespace BackupPlatform.UnitTests.Backups;

public sealed class BackupInputValidationTests
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public sealed record HostPortCase(string Engine, string Host, int? Port, string? Field);

    public static IEnumerable<object[]> SharedCases()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "host-port-cases.json");
        var cases = JsonSerializer.Deserialize<HostPortCase[]>(File.ReadAllText(path), Json)!;
        return cases.Select(item => new object[] { item });
    }

    [Theory]
    [MemberData(nameof(SharedCases))]
    public void AppliesTheSharedHostAndPortRule(HostPortCase item)
    {
        var configuration = new BackupExecutionConfiguration
        {
            Engine = item.Engine,
            Database = "ERP",
            Host = item.Host,
            Port = item.Port,
            IntegratedSecurity = item.Engine == "mssql",
            DatabaseCredentialReference = item.Engine == "postgres" ? "cred-1" : null,
            Destinations = [new BackupDestinationContract { IsPrimary = true, StorageExecutionLocation = "Agent" }],
        };
        var request = new CreateBackupJobRequest("n", Guid.NewGuid(), configuration);

        if (item.Field is null)
        {
            BackupInputValidation.Validate(request);
            return;
        }

        var error = Assert.Throws<InvalidBackupJobException>(() => BackupInputValidation.Validate(request));
        Assert.Equal(item.Field, error.Field);
    }
}
