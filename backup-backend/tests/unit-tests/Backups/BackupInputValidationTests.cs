using System.Text.Json;
using BackupPlatform.Application.Backups;
using BackupPlatform.Contracts.Backups;
using BackupPlatform.Domain.Backups;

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

    [Theory]
    [InlineData(BackupVerificationMethods.ReadBack, true)]
    [InlineData(BackupVerificationMethods.ServerSideChecksum, true)]
    [InlineData("SizeOnly", false)]
    public void Completion_accepts_only_content_checked_verification_methods(string method, bool accepted)
    {
        var connectionId = Guid.NewGuid();
        var startedAt = new DateTimeOffset(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);
        var finishedAt = startedAt.AddSeconds(2);
        var checksum = new string('a', 64);
        var configuration = new BackupConfiguration("file-system", "s5", "localhost", null, true, null, false, false,
            "default", "", true, "Required", "Preferred")
        {
            Destinations = [new BackupDestination("s3", connectionId, true)]
        };
        var request = new BackupTaskCompletionRequest
        {
            LeaseToken = Guid.NewGuid(),
            Status = "Succeeded",
            Artifact = new BackupTaskArtifact
            {
                SizeBytes = 4096,
                SourceChecksum = checksum,
                ArtifactChecksum = checksum,
                CreatedAt = finishedAt,
                SourceMetadataJson = """{"engine":"file-system","databaseName":"s5","backupType":"Full","backupStartedAt":"2026-12-26T12:00:00+00:00","backupFinishedAt":"2026-12-26T12:00:02+00:00","backupVerification":{"state":"Passed","method":"manifest-sha256-readback"}}""",
                AppliedOptionsJson = """{"copyOnly":true,"checksum":true,"compression":false}""",
                Replicas = [new BackupTaskReplica
                {
                    StorageProvider = "s3", StorageTarget = connectionId.ToString("D"), StorageConnectionId = connectionId,
                    Key = "tenant/attempt/full.bak", SizeBytes = 4096, Checksum = checksum,
                    VerificationState = "Verified", VerificationMethod = method,
                    CreatedAt = finishedAt, VerifiedAt = finishedAt.AddSeconds(1)
                }]
            },
            Destinations = [new BackupTaskDestinationResult
            {
                StorageProvider = "s3", StorageConnectionId = connectionId, State = "Verified",
                Upload = "Succeeded", Verification = "Verified", Key = "tenant/attempt/full.bak",
                StartedAt = startedAt, CompletedAt = finishedAt.AddSeconds(1)
            }]
        };
        Assert.Equal(accepted, BackupInputValidation.IsValidCompletion(request, configuration, "Full"));
    }
    [Theory]
    [InlineData("linux", true)]
    [InlineData("windows", false)]
    public void Completion_applies_name_rules_of_the_agent_platform_not_the_server(string platform, bool accepted)
    {
        var connectionId = Guid.NewGuid();
        var startedAt = new DateTimeOffset(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);
        var finishedAt = startedAt.AddSeconds(2);
        var checksum = new string('a', 64);
        var configuration = new BackupConfiguration("file-system", "s5", "localhost", null, true, null, false, false,
            "default", "", true, "Required", "Preferred")
        {
            Destinations = [new BackupDestination("s3", connectionId, true)]
        };
        var request = new BackupTaskCompletionRequest
        {
            LeaseToken = Guid.NewGuid(),
            Status = "Succeeded",
            SkippedFiles = new BackupPlatform.Contracts.Backups.BackupSkippedFiles(250_000, [new("12:30.log", "AccessDenied"), new("docs/msg:2,S", "Locked")]),
            Artifact = new BackupTaskArtifact
            {
                SizeBytes = 4096,
                SourceChecksum = checksum,
                ArtifactChecksum = checksum,
                CreatedAt = finishedAt,
                SourceMetadataJson = """{"engine":"file-system","databaseName":"s5","backupType":"Full","backupStartedAt":"2026-12-26T12:00:00+00:00","backupFinishedAt":"2026-12-26T12:00:02+00:00","backupVerification":{"state":"Passed","method":"manifest-sha256-readback"}}""",
                AppliedOptionsJson = """{"copyOnly":true,"checksum":true,"compression":false}""",
                Replicas = [new BackupTaskReplica
                {
                    StorageProvider = "s3", StorageTarget = connectionId.ToString("D"), StorageConnectionId = connectionId,
                    Key = "tenant/attempt/full.bak", SizeBytes = 4096, Checksum = checksum,
                    VerificationState = "Verified", VerificationMethod = BackupVerificationMethods.ReadBack,
                    CreatedAt = finishedAt, VerifiedAt = finishedAt.AddSeconds(1)
                }]
            },
            Destinations = [new BackupTaskDestinationResult
            {
                StorageProvider = "s3", StorageConnectionId = connectionId, State = "Verified",
                Upload = "Succeeded", Verification = "Verified", Key = "tenant/attempt/full.bak",
                StartedAt = startedAt, CompletedAt = finishedAt.AddSeconds(1)
            }]
        };
        Assert.True(BackupInputValidation.IsValidCompletion(request, configuration, "Full", platform));
        Assert.Equal(accepted, BackupInputValidation.ValidSkippedEntry(new("12:30.log", "AccessDenied"), platform));
        Assert.False(BackupInputValidation.IsValidCompletion(request with { SkippedFiles = new BackupPlatform.Contracts.Backups.BackupSkippedFiles(250_000, null!) }, configuration, "Full", platform));
        Assert.False(BackupInputValidation.IsValidCompletion(request with { SkippedFiles = new BackupPlatform.Contracts.Backups.BackupSkippedFiles(1, [new("a", "Other"), new("b", "Other")]) }, configuration, "Full", platform));
    }
}
