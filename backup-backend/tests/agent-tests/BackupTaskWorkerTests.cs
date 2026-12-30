using System.Text.Json;
using BackupPlatform.Agent.Core.Backup;
using BackupPlatform.Agent.Core.Connectivity;
using BackupPlatform.Agent.Core.Tasks;
using BackupPlatform.AgentTests.Support;
using BackupPlatform.BackupProviders.Abstractions.Database;
using BackupPlatform.Contracts.Backups;
using static BackupPlatform.AgentTests.Support.Failures;

namespace BackupPlatform.AgentTests;

public sealed class BackupTaskWorkerTests
{
    [Fact]
    public async Task Quota_adjustment_uses_the_current_attempt_lease_identity_and_artifact_size()
    {
        await using var harness = new BackupTaskHarness();
        var envelope = harness.Envelope();
        envelope = envelope with { Backup = envelope.Backup! with { MaxArtifactBytes = 1 } };
        harness.Pipeline.Execute = async (request, _, token) =>
        {
            Assert.True(await request.AdjustQuotaReservationAsync!(256, token));
            return harness.Success(request);
        };
        harness.Start();
        Assert.True(harness.Worker.TryPublish(envelope));
        await Wait.UntilAsync(() => harness.Client.Completions.Count == 1, "quota-adjusted result");
        var call = Assert.Single(harness.Client.QuotaReservations);
        Assert.Equal(envelope.Backup!.AttemptId, call.AttemptId);
        Assert.Equal(envelope.Backup.LeaseToken, call.Request.LeaseToken);
        Assert.Equal(256, call.Request.SizeBytes);
        Assert.Equal(TestIdentity.Create().Current.CredentialId, call.CredentialId);
    }

    [Fact]
    public async Task First_backup_size_decision_is_sent_with_the_current_lease_and_upload_means_true()
    {
        await using var harness = new BackupTaskHarness();
        var envelope = harness.Envelope();
        envelope = envelope with { Backup = envelope.Backup! with { MaxArtifactBytes = 0, QuotaDecisionRequired = true } };
        var uploads = new List<bool>();
        harness.Client.OnQuotaDecision = request => AgentBackendResult<BackupQuotaDecisionResponse>.Success(
            new BackupQuotaDecisionResponse { Decision = request.SizeBytes <= 256 ? "upload" : "discard", Code = request.SizeBytes <= 256 ? null : "quota_exceeded" });
        harness.Pipeline.Execute = async (request, _, token) =>
        {
            Assert.True(request.QuotaDecisionRequired);
            uploads.Add(await request.DecideQuotaAsync!(256, token));
            uploads.Add(await request.DecideQuotaAsync!(257, token));
            return harness.Success(request);
        };
        harness.Start();
        Assert.True(harness.Worker.TryPublish(envelope));
        await Wait.UntilAsync(() => harness.Client.Completions.Count == 1, "decided result");
        Assert.Equal([true, false], uploads);
        Assert.All(harness.Client.QuotaDecisions, request => Assert.Equal(envelope.Backup!.LeaseToken, request.LeaseToken));
    }

    [Fact]
    public async Task PostgreSqlBackupSnapshotUsesItsEngineAndNamedPasswordCredential()
    {
        await using var harness = new BackupTaskHarness();
        var task = harness.Envelope(false).Backup!;
        task = task with { Configuration = task.Configuration with { Engine = "postgres", Port = 1433, CopyOnly = false } };
        var factory = new BackupTaskRequestFactory(harness.Credentials, [StagingArea.SameHost(Path.GetTempPath())]);
        var request = await factory.CreateAsync(task, default);
        Assert.Equal("postgres", request.Engine.Value);
        Assert.IsType<PasswordDatabaseCredential>(request.Credential);
        Assert.Equal(1, harness.Credentials.Calls);
    }

    [Theory]
    [InlineData(true, "sales")]
    [InlineData(false, "数据库数据库数据库数据库数据库数据库数据库数据库")]
    public async Task PostgreSqlBackupRefusesIntegratedAuthenticationAndOverlongUtf8IdentifiersBeforeResolvingSecrets(bool integrated, string database)
    {
        await using var harness = new BackupTaskHarness();
        var task = harness.Envelope(integrated).Backup!;
        task = task with { Configuration = task.Configuration with { Engine = "postgres", Database = database } };
        var factory = new BackupTaskRequestFactory(harness.Credentials, [StagingArea.SameHost(Path.GetTempPath())]);
        await Assert.ThrowsAsync<ArgumentException>(() => factory.CreateAsync(task, default).AsTask());
        Assert.Equal(0, harness.Credentials.Calls);
    }

    [Fact]
    public async Task Duplicate_deliveries_before_during_and_after_execution_do_not_repeat_the_pipeline()
    {
        await using var harness = new BackupTaskHarness();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Pipeline.Execute = async (request, _, cancellationToken) =>
        {
            await release.Task.WaitAsync(cancellationToken);
            return harness.Success(request);
        };
        var envelope = harness.Envelope();
        Assert.True(harness.Worker.TryPublish(envelope));
        Assert.False(harness.Worker.TryPublish(envelope));
        harness.Start();
        await Wait.UntilAsync(() => harness.Pipeline.Calls.Count == 1, "provider execution");
        Assert.False(harness.Worker.TryPublish(envelope));
        release.SetResult();
        await Wait.UntilAsync(() => harness.Client.Completions.Count == 1, "terminal result");
        Assert.False(harness.Worker.TryPublish(envelope));
        Assert.Single(harness.Pipeline.Calls);
        Assert.Single(harness.Client.Starts);
    }

    [Fact]
    public async Task A_resumed_attempt_is_accepted_under_its_new_lease_while_the_paused_lease_is_still_unexpired()
    {
        await using var harness = new BackupTaskHarness();
        var envelope = harness.Envelope();
        harness.Start();
        Assert.True(harness.Worker.TryPublish(envelope));
        await Wait.UntilAsync(() => harness.Client.Completions.Count == 1, "first lease result");
        var resumed = envelope with { Backup = envelope.Backup! with { LeaseToken = Guid.NewGuid(), ResumeTransfer = true } };
        Assert.False(harness.Worker.TryPublish(envelope));
        Assert.True(harness.Worker.TryPublish(resumed));
        await Wait.UntilAsync(() => harness.Client.Completions.Count == 2, "resumed lease result");
        Assert.Equal(resumed.Backup!.LeaseToken, harness.Client.Completions.Last().LeaseToken);
    }

    [Fact]
    public async Task A_queued_claim_reaches_completion_without_advancing_the_clock()
    {
        await using var harness = new BackupTaskHarness();
        harness.Start();
        await harness.Time.DrainAsync();
        var queuedAt = harness.Time.GetUtcNow();

        Assert.True(harness.Worker.TryPublish(harness.Envelope()));
        await harness.Time.DrainAsync();

        Assert.Single(harness.Pipeline.Calls);
        Assert.Equal("Succeeded", Assert.Single(harness.Client.Completions).Status);
        Assert.Equal(queuedAt, harness.Time.GetUtcNow());
    }

    [Fact]
    public async Task Start_refusal_does_not_execute_or_complete_and_the_next_attempt_can_run()
    {
        await using var harness = new BackupTaskHarness();
        harness.Client.OnStart = () => Fail<BackupTaskLeaseResponse>(AgentBackendFailureKind.Rejected);
        harness.Start();
        Assert.True(harness.Worker.TryPublish(harness.Envelope()));
        await Wait.UntilAsync(() => harness.Client.Starts.Count == 1, "start refusal");
        harness.Client.OnStart = null;
        var next = harness.Envelope();
        Assert.True(harness.Worker.TryPublish(next));
        await Wait.UntilAsync(() => harness.Client.Completions.Count == 1, "next terminal result");
        Assert.Single(harness.Pipeline.Calls);
        Assert.Equal(next.Backup!.LeaseToken, Assert.Single(harness.Client.Completions).LeaseToken);
    }

    [Fact]
    public async Task Backend_cancellation_reaches_provider_token_and_reports_cancelled()
    {
        await using var harness = new BackupTaskHarness();
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Pipeline.Execute = async (_, _, cancellationToken) =>
        {
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                cancelled.SetResult();
                throw;
            }
            throw new InvalidOperationException();
        };
        harness.Client.OnRenew = () => AgentBackendResult<BackupTaskLeaseResponse>.Success(new BackupTaskLeaseResponse
        {
            LeaseExpiresAt = harness.Time.GetUtcNow().AddSeconds(120), CancellationRequested = true
        });
        harness.Start();
        Assert.True(harness.Worker.TryPublish(harness.Envelope()));
        await Wait.UntilAsync(() => harness.Pipeline.Calls.Count == 1, "provider start");
        await harness.Time.AdvanceAsync(TimeSpan.FromSeconds(10));
        await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await Wait.UntilAsync(() => harness.Client.Completions.Count == 1, "cancelled terminal result");
        var completion = Assert.Single(harness.Client.Completions);
        Assert.Equal("Cancelled", completion.Status);
        Assert.Equal("Cancelled", completion.FailureCode);
        Assert.Null(completion.Artifact);
    }
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Schedule_pause_on_start_or_renewal_reaches_the_pipeline_as_TimeRule_not_operator_or_cancellation(bool onStart)
    {
        await using var harness = new BackupTaskHarness();
        harness.Client.OnStart = () => AgentBackendResult<BackupTaskLeaseResponse>.Success(new BackupTaskLeaseResponse
        {
            LeaseExpiresAt = harness.Time.GetUtcNow().AddSeconds(120), TimeRulePauseRequested = onStart
        });
        harness.Client.OnRenew = () => AgentBackendResult<BackupTaskLeaseResponse>.Success(new BackupTaskLeaseResponse
        {
            LeaseExpiresAt = harness.Time.GetUtcNow().AddSeconds(120), TimeRulePauseRequested = true
        });
        harness.Pipeline.Execute = async (request, _, token) =>
        {
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, request.TimeRulePauseToken);
            }
            catch (OperationCanceledException) when (request.TimeRulePauseToken.IsCancellationRequested)
            {
                Assert.False(token.IsCancellationRequested);
                Assert.False(request.PauseToken.IsCancellationRequested);
                return harness.Success(request) with { Status = DatabaseBackupStatus.Paused, PauseReason = "TimeRule" };
            }
            throw new InvalidOperationException("The schedule must pause the transfer.");
        };
        harness.Start();
        Assert.True(harness.Worker.TryPublish(harness.Envelope()));
        await Wait.UntilAsync(() => harness.Pipeline.Calls.Count == 1, "transfer start");
        if (!onStart) await harness.Time.AdvanceAsync(TimeSpan.FromSeconds(10));
        await Wait.UntilAsync(() => harness.Client.Completions.Count == 1, "paused completion");
        var completion = Assert.Single(harness.Client.Completions);
        Assert.Equal("Paused", completion.Status);
        Assert.Equal("TimeRule", completion.FailureCode);
        Assert.Null(completion.Artifact);
    }


    [Theory]
    [InlineData(AgentBackendFailureKind.Rejected, 10)]
    [InlineData(AgentBackendFailureKind.Transient, 120)]
    public async Task Lost_or_expired_lease_cancels_provider_without_sending_a_terminal_mutation(AgentBackendFailureKind failure, int seconds)
    {
        await using var harness = new BackupTaskHarness();
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Pipeline.Execute = async (request, _, token) =>
        {
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
            }
            catch (OperationCanceledException)
            {
                cancelled.SetResult();
                return harness.Success(request);
            }
            throw new InvalidOperationException();
        };
        harness.Client.OnRenew = () => Fail<BackupTaskLeaseResponse>(failure);
        harness.Start();
        Assert.True(harness.Worker.TryPublish(harness.Envelope()));
        await Wait.UntilAsync(() => harness.Pipeline.Calls.Count == 1, "provider start");
        await harness.Time.AdvanceAsync(TimeSpan.FromSeconds(seconds));
        await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(5));
        harness.Pipeline.Execute = (request, _, _) => Task.FromResult(harness.Success(request));
        var next = harness.Envelope();
        Assert.True(harness.Worker.TryPublish(next));
        await Wait.UntilAsync(() => harness.Client.Completions.Count == 1, "next attempt terminal result");
        Assert.Equal(next.Backup!.LeaseToken, Assert.Single(harness.Client.Completions).LeaseToken);
    }

    [Fact]
    public async Task Progress_is_coalesced_and_transport_losses_do_not_change_the_verified_result()
    {
        await using var harness = new BackupTaskHarness();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Pipeline.Execute = async (request, progress, token) =>
        {
            for (var percent = 0; percent <= 100; percent++)
            {
                progress!.Report(new BackupProgress(BackupExecutionStage.BackingUp, percent, null, null, harness.Time.GetUtcNow()));
            }
            await release.Task.WaitAsync(token);
            return harness.Success(request);
        };
        harness.Client.OnProgress = () => Fail<bool>(AgentBackendFailureKind.Transient);
        var envelope = harness.Envelope();
        harness.Start();
        Assert.True(harness.Worker.TryPublish(envelope));
        await Wait.UntilAsync(() => harness.Pipeline.Calls.Count == 1, "provider start");
        Assert.Empty(harness.Client.Progress);
        await harness.Time.AdvanceAsync(TimeSpan.FromSeconds(2));
        await Wait.UntilAsync(() => harness.Client.Progress.Count == 1, "coalesced progress");
        Assert.Equal(100, Assert.Single(harness.Client.Progress).Percent);
        release.SetResult();
        await Wait.UntilAsync(() => harness.Client.Completions.Count == 1, "successful result");
        var completion = Assert.Single(harness.Client.Completions);
        Assert.Equal("Succeeded", completion.Status);
        Assert.Null(completion.FailureCode);
        var artifact = Assert.IsType<BackupTaskArtifact>(completion.Artifact);
        Assert.Equal(new string('a', 64), artifact.SourceChecksum);
        Assert.Equal(new string('b', 64), artifact.ArtifactChecksum);
        var replica = Assert.Single(artifact.Replicas);
        Assert.Equal(artifact.ArtifactChecksum, replica.Checksum);
        Assert.Equal(256, replica.SizeBytes);
        Assert.Equal("Verified", replica.VerificationState);
        Assert.Equal("ReadBack", replica.VerificationMethod);
        Assert.Equal($"backups/{envelope.Backup!.TenantId:N}/{envelope.Backup.JobId:N}/{envelope.Backup.RunId:N}/{envelope.Backup.AttemptId:N}/source.bak.gz", replica.Key);
        using var metadata = JsonDocument.Parse(artifact.SourceMetadataJson);
        Assert.Equal("Sales", metadata.RootElement.GetProperty("databaseName").GetString());
        Assert.Equal("Full", metadata.RootElement.GetProperty("backupType").GetString());
        Assert.Equal("16.0", metadata.RootElement.GetProperty("instance").GetProperty("version").GetString());
        Assert.Equal("simple", metadata.RootElement.GetProperty("details").GetProperty("recovery-model").GetString());
        Assert.Equal("RESTORE VERIFYONLY", metadata.RootElement.GetProperty("backupVerification").GetProperty("method").GetString());
        using var options = JsonDocument.Parse(artifact.AppliedOptionsJson);
        Assert.False(options.RootElement.GetProperty("compression").GetBoolean());
        Assert.Equal(0, harness.Credentials.Calls);
        Assert.IsType<IntegratedDatabaseCredential>(Assert.Single(harness.Pipeline.Calls).Credential);
    }

    [Theory]
    [InlineData(BackupFailureKind.PreCheckFailed, "PreCheckFailed")]
    [InlineData(BackupFailureKind.SqlBackupFailed, "SqlBackupFailed")]
    [InlineData(BackupFailureKind.VerificationFailed, "VerificationFailed")]
    [InlineData(BackupFailureKind.SourceHashFailed, "HashFailed")]
    [InlineData(BackupFailureKind.ArtifactPreparationFailed, "InternalError")]
    [InlineData(BackupFailureKind.StorageWriteFailed, "StorageWriteFailed")]
    [InlineData(BackupFailureKind.ReplicaVerificationFailed, "ReplicaVerificationFailed")]
    public async Task Provider_failure_categories_are_mapped_without_forwarding_diagnostics(BackupFailureKind kind, string expected)
    {
        await using var harness = new BackupTaskHarness();
        harness.Pipeline.Execute = (_, _, _) => Task.FromResult(new DatabaseBackupPipelineResult
        {
            Status = DatabaseBackupStatus.Failed, FinalStage = BackupExecutionStage.Failed,
            StartedAt = harness.Time.GetUtcNow(), FinishedAt = harness.Time.GetUtcNow(),
            Failure = new BackupFailure(kind, BackupExecutionStage.BackingUp, "internal-detail", "password=should-not-be-forwarded")
        });
        harness.Start();
        Assert.True(harness.Worker.TryPublish(harness.Envelope(false)));
        await Wait.UntilAsync(() => harness.Client.Completions.Count == 1, "failure result");
        var completion = Assert.Single(harness.Client.Completions);
        Assert.Equal("Failed", completion.Status);
        Assert.Equal(expected, completion.FailureCode);
        Assert.Null(completion.Artifact);
        Assert.DoesNotContain("should-not-be-forwarded", JsonSerializer.Serialize(completion), StringComparison.Ordinal);
        Assert.Equal(1, harness.Credentials.Calls);
    }

    [Fact]
    public async Task Completion_transport_retry_reuses_the_terminal_result_and_current_identity_without_repeating_provider()
    {
        await using var harness = new BackupTaskHarness();
        harness.Client.OnComplete = count => count == 1 ? Fail<bool>(AgentBackendFailureKind.Transient) : AgentBackendResult<bool>.Success(true);
        harness.Start();
        Assert.True(harness.Worker.TryPublish(harness.Envelope()));
        await Wait.UntilAsync(() => harness.Client.Completions.Count == 1, "first completion");
        var rotated = Guid.NewGuid();
        harness.Store.Identity = TestIdentity.Create(TestIdentity.RotatedSecret, rotated);
        await harness.Time.AdvanceAsync(TimeSpan.FromSeconds(2));
        await Wait.UntilAsync(() => harness.Client.Completions.Count == 2, "completion retry");
        var results = harness.Client.Completions.ToArray();
        Assert.Same(results[0], results[1]);
        Assert.Single(harness.Pipeline.Calls);
        Assert.Equal(rotated, harness.Client.CompletionCredentials.Last());
    }

    [Fact]
    public async Task Unsupported_protocol_type_identity_and_expired_claims_are_not_executed()
    {
        await using var harness = new BackupTaskHarness();
        var envelope = harness.Envelope();
        Assert.False(harness.Worker.TryPublish(envelope with { Type = "unknown" }));
        Assert.False(harness.Worker.TryPublish(envelope with { Id = Guid.NewGuid().ToString() }));
        Assert.False(harness.Worker.TryPublish(envelope with { Backup = envelope.Backup! with { Version = 2 } }));
        Assert.False(harness.Worker.TryPublish(envelope with { Backup = envelope.Backup! with { LeaseExpiresAt = harness.Time.GetUtcNow() } }));
        harness.Start();
        Assert.True(harness.Worker.TryPublish(envelope));
        await Wait.UntilAsync(() => harness.Client.Completions.Count == 1, "valid claim completion");
        Assert.Single(harness.Pipeline.Calls);
        Assert.Single(harness.Client.Starts);
    }

    [Fact]
    public async Task A_differential_snapshot_is_executed_with_its_type()
    {
        await using var harness = new BackupTaskHarness();
        var original = harness.Envelope();
        var envelope = original with { Backup = original.Backup! with { BackupType = "Differential" } };
        DatabaseBackupPipelineRequest? seen = null;
        harness.Pipeline.Execute = (request, _, _) =>
        {
            seen = request;
            return Task.FromResult(harness.Success(request));
        };
        harness.Start();
        Assert.True(harness.Worker.TryPublish(envelope));
        await Wait.UntilAsync(() => harness.Client.Completions.Count == 1, "differential completion");
        Assert.Equal(DatabaseBackupType.Differential, seen!.BackupType);
    }

    [Fact]
    public async Task A_transaction_log_snapshot_is_executed_with_its_type()
    {
        await using var harness = new BackupTaskHarness();
        var original = harness.Envelope();
        var envelope = original with { Backup = original.Backup! with { BackupType = "TransactionLog" } };
        DatabaseBackupPipelineRequest? seen = null;
        harness.Pipeline.Execute = (request, _, _) =>
        {
            seen = request;
            return Task.FromResult(harness.Success(request));
        };
        harness.Start();
        Assert.True(harness.Worker.TryPublish(envelope));
        await Wait.UntilAsync(() => harness.Client.Completions.Count == 1, "log completion");
        Assert.Equal(DatabaseBackupType.TransactionLog, seen!.BackupType);
    }

    [Fact]
    public async Task Queue_capacity_is_bounded_and_a_second_attempt_waits_for_the_active_provider()
    {
        await using var harness = new BackupTaskHarness();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Pipeline.Execute = async (request, _, token) =>
        {
            await release.Task.WaitAsync(token);
            return harness.Success(request);
        };
        harness.Start();
        Assert.True(harness.Worker.TryPublish(harness.Envelope()));
        await Wait.UntilAsync(() => harness.Pipeline.Calls.Count == 1, "first provider start");
        Assert.True(harness.Worker.TryPublish(harness.Envelope()));
        Assert.False(harness.Worker.TryPublish(harness.Envelope()));
        Assert.Single(harness.Pipeline.Calls);
        release.SetResult();
        await Wait.UntilAsync(() => harness.Client.Completions.Count == 2, "both accepted attempts complete");
        Assert.Equal(2, harness.Pipeline.Calls.Count);
    }

    [Fact]
    public async Task Cancellation_in_claim_does_not_resolve_credentials_or_execute_provider()
    {
        await using var harness = new BackupTaskHarness();
        var envelope = harness.Envelope(false);
        harness.Start();
        Assert.True(harness.Worker.TryPublish(envelope with { Backup = envelope.Backup! with { CancellationRequested = true } }));
        await Wait.UntilAsync(() => harness.Client.Completions.Count == 1, "claim cancellation");
        Assert.Equal("Cancelled", Assert.Single(harness.Client.Completions).Status);
        Assert.Empty(harness.Pipeline.Calls);
        Assert.Equal(0, harness.Credentials.Calls);
    }

    [Theory]
    [InlineData("../escape", "default")]
    [InlineData("backups", "/arbitrary/staging")]
    public async Task Invalid_configuration_is_completed_safely_without_provider_execution(string prefix, string staging)
    {
        await using var harness = new BackupTaskHarness();
        var envelope = harness.Envelope();
        harness.Start();
        Assert.True(harness.Worker.TryPublish(envelope with
        {
            Backup = envelope.Backup! with { Configuration = envelope.Backup.Configuration with { StoragePrefix = prefix, StagingReference = staging } }
        }));
        await Wait.UntilAsync(() => harness.Client.Completions.Count == 1, "invalid configuration result");
        var completion = Assert.Single(harness.Client.Completions);
        Assert.Equal("Failed", completion.Status);
        Assert.Equal("InternalError", completion.FailureCode);
        Assert.Empty(harness.Pipeline.Calls);
    }

    [Fact]
    public async Task Empty_storage_prefix_still_scopes_replica_to_tenant_job_run_and_attempt()
    {
        await using var harness = new BackupTaskHarness();
        var envelope = harness.Envelope();
        harness.Start();
        Assert.True(harness.Worker.TryPublish(envelope with
        {
            Backup = envelope.Backup! with { Configuration = envelope.Backup.Configuration with { StoragePrefix = "" } }
        }));
        await Wait.UntilAsync(() => harness.Client.Completions.Count == 1, "scoped artifact");
        var replica = Assert.Single(Assert.Single(harness.Client.Completions).Artifact!.Replicas);
        Assert.Equal($"{envelope.Backup!.TenantId:N}/{envelope.Backup.JobId:N}/{envelope.Backup.RunId:N}/{envelope.Backup.AttemptId:N}/source.bak.gz", replica.Key);
    }

    [Theory]
    [InlineData(BackupFailureKind.PreCheckFailed, BackupFailureCause.DatabaseUnavailable, "DatabaseUnavailable")]
    [InlineData(BackupFailureKind.SqlBackupFailed, BackupFailureCause.Timeout, "OperationTimedOut")]
    [InlineData(BackupFailureKind.PreCheckFailed, BackupFailureCause.DatabaseNotFound, "DatabaseNotFound")]
    [InlineData(BackupFailureKind.PreCheckFailed, BackupFailureCause.InvalidConfiguration, "InvalidConfiguration")]
    [InlineData(BackupFailureKind.PreCheckFailed, BackupFailureCause.Unsupported, "UnsupportedCapability")]
    [InlineData(BackupFailureKind.PreCheckFailed, BackupFailureCause.AuthenticationFailed, "AuthenticationFailed")]
    [InlineData(BackupFailureKind.SqlBackupFailed, BackupFailureCause.PermissionDenied, "PermissionDenied")]
    [InlineData(BackupFailureKind.PreCheckFailed, BackupFailureCause.StagingInvalid, "StagingInvalid")]
    [InlineData(BackupFailureKind.PreCheckFailed, BackupFailureCause.ServerCertificateUntrusted, "ServerCertificateUntrusted")]
    [InlineData(BackupFailureKind.PreCheckFailed, BackupFailureCause.ServerTlsUnavailable, "ServerTlsUnavailable")]
    [InlineData(BackupFailureKind.PreCheckFailed, BackupFailureCause.AgentNotConfigured, "AgentNotConfigured")]
    [InlineData(BackupFailureKind.StorageWriteFailed, BackupFailureCause.StorageAuthenticationFailed, "StorageAuthenticationFailed")]
    [InlineData(BackupFailureKind.StorageWriteFailed, BackupFailureCause.StorageHostKeyMismatch, "StorageHostKeyMismatch")]
    [InlineData(BackupFailureKind.StorageWriteFailed, BackupFailureCause.StorageUnsupportedSecurity, "StorageUnsupportedSecurity")]
    [InlineData(BackupFailureKind.StorageWriteFailed, BackupFailureCause.StorageShareNotFound, "StorageShareNotFound")]
    [InlineData(BackupFailureKind.StorageWriteFailed, BackupFailureCause.StorageFolderNotFound, "StorageFolderNotFound")]
    [InlineData(BackupFailureKind.StorageWriteFailed, BackupFailureCause.StorageTlsNotOffered, "StorageTlsNotOffered")]
    [InlineData(BackupFailureKind.StorageWriteFailed, BackupFailureCause.StorageCertificateUntrusted, "StorageCertificateUntrusted")]
    [InlineData(BackupFailureKind.StorageWriteFailed, BackupFailureCause.StorageCertificateMismatch, "StorageCertificateMismatch")]
    [InlineData(BackupFailureKind.StorageWriteFailed, BackupFailureCause.StorageTlsSessionReuseRequired, "StorageTlsSessionReuseRequired")]
    [InlineData(BackupFailureKind.StorageWriteFailed, BackupFailureCause.StorageUnavailable, "StorageUnavailable")]
    [InlineData(BackupFailureKind.PreCheckFailed, BackupFailureCause.Unclassified, "PreCheckFailed")]
    [InlineData(BackupFailureKind.StorageWriteFailed, BackupFailureCause.Unclassified, "StorageWriteFailed")]
    public async Task Failure_cause_decides_the_wire_code_before_the_kind_and_no_diagnostics_are_forwarded(
        BackupFailureKind kind, BackupFailureCause cause, string expected)
    {
        await using var harness = new BackupTaskHarness();
        harness.Pipeline.Execute = (_, _, _) => Task.FromResult(new DatabaseBackupPipelineResult
        {
            Status = DatabaseBackupStatus.Failed, FinalStage = BackupExecutionStage.Failed,
            StartedAt = harness.Time.GetUtcNow(), FinishedAt = harness.Time.GetUtcNow(),
            Failure = new BackupFailure(kind, BackupExecutionStage.BackingUp, "internal-detail", "password=should-not-be-forwarded", cause)
        });
        harness.Start();
        Assert.True(harness.Worker.TryPublish(harness.Envelope(false)));
        await Wait.UntilAsync(() => harness.Client.Completions.Count == 1, "failure result");
        var completion = Assert.Single(harness.Client.Completions);
        Assert.Equal("Failed", completion.Status);
        Assert.Equal(expected, completion.FailureCode);
    }

    [Fact]
    public async Task Storage_insufficient_space_reason_maps_to_non_retryable_wire_code()
    {
        await using var harness = new BackupTaskHarness();
        harness.Pipeline.Execute = (_, _, _) => Task.FromResult(new DatabaseBackupPipelineResult
        {
            Status = DatabaseBackupStatus.Failed, FinalStage = BackupExecutionStage.Failed,
            StartedAt = harness.Time.GetUtcNow(), FinishedAt = harness.Time.GetUtcNow(),
            Failure = new BackupFailure(BackupFailureKind.StorageWriteFailed, BackupExecutionStage.Uploading, BackupPipelineReasons.StorageInsufficientSpace, "Central full")
        });
        harness.Start();
        Assert.True(harness.Worker.TryPublish(harness.Envelope(false)));
        await Wait.UntilAsync(() => harness.Client.Completions.Count == 1, "insufficient space failure result");
        var completion = Assert.Single(harness.Client.Completions);
        Assert.Equal("Failed", completion.Status);
        Assert.Equal("StorageInsufficientSpace", completion.FailureCode);
        Assert.DoesNotContain("should-not-be-forwarded", JsonSerializer.Serialize(completion), StringComparison.Ordinal);
        Assert.DoesNotContain("internal-detail", JsonSerializer.Serialize(completion), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Cancellation_stays_cancelled_whatever_cause_is_attached()
    {
        await using var harness = new BackupTaskHarness();
        harness.Pipeline.Execute = (_, _, _) => Task.FromResult(new DatabaseBackupPipelineResult
        {
            Status = DatabaseBackupStatus.Cancelled, FinalStage = BackupExecutionStage.Cancelled,
            StartedAt = harness.Time.GetUtcNow(), FinishedAt = harness.Time.GetUtcNow(),
            Failure = new BackupFailure(BackupFailureKind.Cancelled, BackupExecutionStage.BackingUp, "cancelled", "The backup was cancelled.", BackupFailureCause.Timeout)
        });
        harness.Start();
        Assert.True(harness.Worker.TryPublish(harness.Envelope(false)));
        await Wait.UntilAsync(() => harness.Client.Completions.Count == 1, "cancelled result");
        var completion = Assert.Single(harness.Client.Completions);
        Assert.Equal("Cancelled", completion.Status);
        Assert.Equal("Cancelled", completion.FailureCode);
    }

    [Theory]
    [InlineData(DatabaseBackupStatus.Failed, BackupFailureKind.SqlBackupFailed, "SqlBackupFailed")]
    [InlineData(DatabaseBackupStatus.Cancelled, BackupFailureKind.Cancelled, "Cancelled")]
    public async Task Failure_before_transfer_does_not_publish_artifact_from_partial_source_metadata(
        DatabaseBackupStatus status, BackupFailureKind failure, string expectedCode)
    {
        await using var harness = new BackupTaskHarness();
        harness.Pipeline.Execute = (request, _, _) => Task.FromResult(harness.Success(request) with
        {
            Status = status,
            FinalStage = status == DatabaseBackupStatus.Cancelled ? BackupExecutionStage.Cancelled : BackupExecutionStage.Failed,
            Failure = new BackupFailure(failure, BackupExecutionStage.BackingUp, "partial-result", "A safe provider failure."),
            Verification = BackupVerification.NotRun,
            Destinations = []
        });
        harness.Start();
        Assert.True(harness.Worker.TryPublish(harness.Envelope()));
        await Wait.UntilAsync(() => harness.Client.Completions.Count == 1, "partial terminal result");
        var completion = Assert.Single(harness.Client.Completions);
        Assert.Equal(status.ToString(), completion.Status);
        Assert.Equal(expectedCode, completion.FailureCode);
        Assert.Null(completion.Artifact);
        Assert.Empty(completion.Destinations);
    }

    [Fact]
    public async Task Credential_resolution_failure_is_internal_error_without_secret_details_or_provider_execution()
    {
        await using var harness = new BackupTaskHarness();
        harness.Credentials.Failure = new InvalidOperationException("Password=must-never-leave-host");
        harness.Start();
        Assert.True(harness.Worker.TryPublish(harness.Envelope(false)));
        await Wait.UntilAsync(() => harness.Client.Completions.Count == 1, "credential error result");
        var completion = Assert.Single(harness.Client.Completions);
        Assert.Equal("Failed", completion.Status);
        Assert.Equal("InternalError", completion.FailureCode);
        Assert.Empty(harness.Pipeline.Calls);
        Assert.DoesNotContain("must-never-leave-host", JsonSerializer.Serialize(completion), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Terminal_retry_stops_when_lease_expires_and_never_reexecutes_the_finished_provider()
    {
        await using var harness = new BackupTaskHarness();
        harness.Client.OnComplete = _ => Fail<bool>(AgentBackendFailureKind.Transient);
        harness.Client.OnRenew = () => Fail<BackupTaskLeaseResponse>(AgentBackendFailureKind.Transient);
        harness.Start();
        Assert.True(harness.Worker.TryPublish(harness.Envelope()));
        await Wait.UntilAsync(() => harness.Client.Completions.Count == 1, "first terminal request");
        await harness.Time.AdvanceAsync(TimeSpan.FromSeconds(120));
        harness.Client.OnComplete = null;
        harness.Client.OnRenew = null;
        var next = harness.Envelope();
        Assert.True(harness.Worker.TryPublish(next));
        await Wait.UntilAsync(() => harness.Client.Completions.Any(result => result.LeaseToken == next.Backup!.LeaseToken), "next attempt result");
        Assert.Single(harness.Client.Completions, result => result.LeaseToken == next.Backup!.LeaseToken);
        Assert.Equal(2, harness.Pipeline.Calls.Count);
    }
}
