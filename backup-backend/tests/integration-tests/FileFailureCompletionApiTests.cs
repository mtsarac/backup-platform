extern alias AgentCore;

using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using AgentCore::BackupPlatform.Agent.Core.Backup;
using AgentCore::BackupPlatform.Agent.Core.Restore;
using AgentCore::BackupPlatform.Agent.Core.Tasks;
using BackupPlatform.BackupProviders.Abstractions.Database;
using BackupPlatform.Contracts.Backups;
using BackupPlatform.Contracts.Restores;
using BackupPlatform.Domain.Backups;

namespace BackupPlatform.IntegrationTests;

public sealed class FileFailureCompletionApiTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
{
    [Fact]
    public async Task Backup_file_and_staging_disk_full_completions_from_agent_mapper_roundtrip_over_http()
    {
        await using var scenario = await BackupApiScenario.CreateAsync(fixture);
        var jobId = await scenario.CreateJobAsync();
        var cases = new (BackupFailureCause Cause, string ExpectedCode, string? FailureDetail)[]
        {
            (BackupFailureCause.FileAccessDenied, BackupFailureCodes.FileAccessDenied, "private/key.pem"),
            (BackupFailureCause.FileLocked, BackupFailureCodes.FileLocked, "db/lock.bin"),
            (BackupFailureCause.FileBackupFailed, BackupFailureCodes.FileBackupFailed, "docs/corrupt.txt"),
            (BackupFailureCause.StagingDiskFull, BackupFailureCodes.StagingDiskFull, null)
        };

        foreach (var (cause, expectedCode, failureDetail) in cases)
        {
            var runId = await scenario.StartRunAsync(jobId);
            var claim = await scenario.ClaimAsync();
            await scenario.StartAttemptAsync(claim);
            var now = scenario.Clock.GetUtcNow();
            var snapshot = new BackupTaskSnapshot
            {
                RunId = claim.RunId,
                JobId = jobId,
                TenantId = scenario.Setup.Tenant.Id.Value,
                AttemptId = claim.AttemptId,
                AttemptNumber = claim.AttemptNumber,
                LeaseToken = claim.LeaseToken,
                LeaseExpiresAt = now.AddMinutes(2),
                Configuration = new BackupExecutionConfiguration { Engine = "file-system", Database = "files" }
            };
            var failure = new BackupFailure(BackupFailureKind.VerificationFailed, BackupExecutionStage.BackingUp, "file-failure", "failed", cause)
            {
                FailureDetail = failureDetail
            };
            var pipelineResult = new DatabaseBackupPipelineResult
            {
                Status = DatabaseBackupStatus.Failed,
                FinalStage = BackupExecutionStage.BackingUp,
                Failure = failure,
                StartedAt = now,
                FinishedAt = now,
                BackupStartedAt = now
            };
            var completion = BackupTaskResultMapper.Map(snapshot, pipelineResult);

            using var response = await scenario.CompleteRawAsync(claim, completion);
            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);

            var run = await scenario.RunAsync(runId);
            Assert.Equal("Failed", BackupApiScenario.StatusOf(run));
            Assert.Equal(expectedCode, run.GetProperty("reasonCode").GetString());
            if (failureDetail is null)
                Assert.True(!run.TryGetProperty("failureDetail", out var detailProp) || detailProp.ValueKind == JsonValueKind.Null);
            else
                Assert.Equal(failureDetail, run.GetProperty("failureDetail").GetString());
        }
    }

    [Fact]
    public async Task Restore_file_failure_completions_from_agent_mapper_roundtrip_over_http()
    {
        await using var scenario = await RestoreApiScenario.CreateAsync(fixture);
        var backup = await scenario.AcceptBackupAsync();
        var codes = new[]
        {
            RestoreAgentFailureCodes.FileTargetNotWritable,
            RestoreAgentFailureCodes.FileLocked,
            RestoreAgentFailureCodes.FileDiskFull,
            RestoreAgentFailureCodes.FileTargetExists,
            RestoreAgentFailureCodes.FileRestoreFailed
        };

        foreach (var expectedCode in codes)
        {
            var restoreId = (await scenario.StartAsync(backup.ArtifactId)).GetProperty("id").GetGuid();
            var task = await scenario.MustPollRestoreAsync();
            using (var started = await scenario.StartAttemptRawAsync(task))
                Assert.Equal(HttpStatusCode.OK, started.StatusCode);
            var now = scenario.Clock.GetUtcNow();
            var snapshotNode = JsonNode.Parse(task.Snapshot.GetRawText())!;
            snapshotNode["target"] ??= new JsonObject();
            foreach (var part in snapshotNode["parts"]!.AsArray())
                if (part is JsonObject entry) entry["source"] ??= new JsonObject();
            var snapshot = snapshotNode.Deserialize<RestoreTaskSnapshot>(new JsonSerializerOptions(JsonSerializerDefaults.Web))! with
            {
                LeaseExpiresAt = now.AddMinutes(2)
            };
            var pipelineResult = new DatabaseRestorePipelineResult
            {
                Status = DatabaseRestoreStatus.Failed,
                FinalStage = RestoreExecutionStage.Restoring,
                Failure = new RestorePipelineFailure(expectedCode, RestoreExecutionStage.Restoring, "file-restore-failed", "restore failed", 1),
                TargetState = DatabaseRestoreTargetState.NotModified,
                StartedAt = now,
                FinishedAt = now
            };
            var completion = RestoreTaskResultMapper.Map(snapshot, pipelineResult);

            using var response = await scenario.CompleteRawAsync(task, completion);
            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);

            var view = await scenario.RestoreAsync(restoreId);
            Assert.Equal("Failed", RestoreApiScenario.StatusOf(view));
            Assert.Equal(expectedCode, view.GetProperty("failureCode").GetString());
        }
    }

    [Fact]
    public async Task A_successful_file_backup_with_skipped_files_roundtrips_over_http()
    {
        await using var scenario = await BackupApiScenario.CreateAsync(fixture);
        await BackupStoreHarness.EnsureConnectionAsync(scenario.World.Database, scenario.Setup.Tenant.Id, "local");
        using var created = await scenario.CreateJobRawAsync(new
        {
            name = "Files",
            agentId = scenario.Agent.AgentId,
            configuration = new BackupExecutionConfiguration
            {
                Engine = "file-system", Database = "files", Host = "localhost", IntegratedSecurity = true,
                Destinations = [BackupTestDestinations.Local(location: "Backend")], EncryptionPolicy = "Off",
                Files = new BackupFileSelection { Includes = ["**"], SymlinkPolicy = "Skip" }
            }
        });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var jobId = AgentWorld.ReadJson(created).GetProperty("id").GetGuid();
        var runId = await scenario.StartRunAsync(jobId);
        var claim = await scenario.ClaimAsync();
        await scenario.StartAttemptAsync(claim);
        var now = scenario.Clock.GetUtcNow();
        var success = scenario.SuccessRequest(claim, database: "files");
        var completion = new BackupTaskCompletionRequest
        {
            LeaseToken = claim.LeaseToken,
            Status = "Succeeded",
            Artifact = success.Artifact! with
            {
                SourceMetadataJson = JsonSerializer.Serialize(new
                {
                    engine = "file-system", databaseName = "files", backupType = "Full",
                    backupStartedAt = now.AddSeconds(-10), backupFinishedAt = now.AddSeconds(-5),
                    backupVerification = new { state = "Passed", method = "manifest-sha256-readback" }
                })
            },
            Destinations = success.Destinations,
            SkippedFiles = new(250_000,
            [
                new("12:30.log", "AccessDenied"),
                new(@"docs/literal\name", "Locked"),
                new("../escape.txt", "Vanished"),
                new("docs/secret.txt", "Unexpected"),
                new("docs/old.txt", "Vanished")
            ])
        };
        foreach (var invalid in new BackupPlatform.Contracts.Backups.BackupSkippedFiles[]
                 { new(1, null!), new(1, [null!]), new(0, []), new(1, [new("a", "Other"), new("b", "Other")]) })
        {
            using var rejected = await scenario.CompleteRawAsync(claim, completion with { SkippedFiles = invalid });
            Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
            Assert.Equal("Running", BackupApiScenario.StatusOf(await scenario.RunAsync(runId)));
        }

        using var response = await scenario.CompleteRawAsync(claim, completion);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        using var replay = await scenario.CompleteRawAsync(claim, completion);
        Assert.Equal(HttpStatusCode.NoContent, replay.StatusCode);

        var run = await scenario.RunAsync(runId);
        Assert.Equal("Succeeded", BackupApiScenario.StatusOf(run));
        var skipped = run.GetProperty("skippedFiles");
        Assert.Equal(250_000, skipped.GetProperty("count").GetInt32());
        Assert.Equal(new[] { "12:30.log", @"docs/literal\name", "docs/old.txt" },
            skipped.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("path").GetString()));
        Assert.Equal("AccessDenied", skipped.GetProperty("items")[0].GetProperty("reason").GetString());
        var session = await scenario.SessionAsync();
        using var historyResponse = await session.SendAsync(HttpMethod.Get, $"/api/tenants/{scenario.Setup.Tenant.Id.Value}/backup-jobs/{jobId}/history");
        Assert.Equal(HttpStatusCode.OK, historyResponse.StatusCode);
        var history = AgentWorld.ReadJson(historyResponse);
        Assert.Equal(250_000, history.GetProperty("items")[0].GetProperty("skippedFiles").GetProperty("count").GetInt32());

        var emptySanitizedRunId = await scenario.StartRunAsync(jobId);
        var emptyClaim = await scenario.ClaimAsync();
        await scenario.StartAttemptAsync(emptyClaim);
        var emptySuccess = scenario.SuccessRequest(emptyClaim, database: "files");
        var emptyCompletion = completion with
        {
            LeaseToken = emptyClaim.LeaseToken,
            Artifact = emptySuccess.Artifact! with { SourceMetadataJson = completion.Artifact!.SourceMetadataJson },
            Destinations = emptySuccess.Destinations,
            SkippedFiles = new(1, [])
        };
        using var emptyResponse = await scenario.CompleteRawAsync(emptyClaim, emptyCompletion);
        Assert.Equal(HttpStatusCode.NoContent, emptyResponse.StatusCode);
        var emptyRun = await scenario.RunAsync(emptySanitizedRunId);
        Assert.Equal(1, emptyRun.GetProperty("skippedFiles").GetProperty("count").GetInt32());
        Assert.Empty(emptyRun.GetProperty("skippedFiles").GetProperty("items").EnumerateArray());
    }
}
