using BackupPlatform.Agent.Core.Backup;
using BackupPlatform.BackupProviders.Abstractions.Database;
using BackupPlatform.StorageProviders.Abstractions;
using System.Security.Cryptography;
using BackupPlatform.Encryption;

namespace BackupPlatform.UnitTests.Backup;

/// <summary>One engine backup, one artifact, N independently transferred and verified copies, driven through the real pipeline with fake storages.</summary>
public sealed class MultiDestinationPipelineTests : IDisposable
{
    private readonly PipelineHarness _h = new();

    public void Dispose() => _h.Dispose();

    private InMemoryStorage NewStorage() => new(_h);

    private static BackupPipelineDestination Destination(string provider, InMemoryStorage storage, bool primary = false) =>
        new(new StorageProviderId(provider), storage, Guid.NewGuid(), primary);

    private DatabaseBackupPipelineRequest Request(IReadOnlyList<BackupPipelineDestination> destinations, int required = 1, TimeSpan? timeout = null, long? maxBytes = null, StagingFailurePolicy? onFailure = null)
    {
        var single = _h.Request();
        return new DatabaseBackupPipelineRequest(single.Engine, single.Connection, single.Credential, single.DatabaseName, single.Staging,
            destinations[0].Storage, single.StoragePrefix, single.Options, single.Overwrite, stagingOnFailure: onFailure ?? single.StagingOnFailure)
        {
            StorageOverride = destinations[0].StorageOverride,
            Destinations = destinations,
            RequiredVerifiedReplicas = required,
            DestinationTimeout = timeout,
            MaxArtifactBytes = maxBytes
        };
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Hard_quota_adjustment_precedes_every_destination_and_can_allow_growth(bool allowed)
    {
        var stores = new[] { NewStorage(), NewStorage() };
        var calls = 0;
        var request = Request([Destination("local", stores[0], true), Destination("sftp", stores[1])],
            maxBytes: PipelineHarness.BackupBytes.LongLength - 1) with
        {
            AdjustQuotaReservationAsync = (size, _) =>
            {
                calls++;
                Assert.Equal(PipelineHarness.BackupBytes.LongLength, size);
                Assert.All(stores, store => Assert.Empty(store.Objects));
                return Task.FromResult(allowed);
            }
        };
        var result = await _h.RunAsync(request);
        Assert.Equal(1, calls);
        Assert.Equal(allowed ? DatabaseBackupStatus.Succeeded : DatabaseBackupStatus.Failed, result.Status);
        if (!allowed)
        {
            Assert.Equal(BackupPipelineReasons.QuotaExceeded, result.Failure!.ReasonCode);
            Assert.All(stores, store => Assert.Empty(store.Objects));
        }
        else Assert.All(stores, store => Assert.Equal(PipelineHarness.BackupBytes, Assert.Single(store.Objects).Value));
        Assert.Empty(_h.StagedFiles);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Missing_or_failed_quota_adjustment_never_writes_a_destination(bool missing)
    {
        var stores = new[] { NewStorage(), NewStorage() };
        var request = Request([Destination("local", stores[0], true), Destination("central", stores[1])],
            maxBytes: PipelineHarness.BackupBytes.LongLength) with
        {
            AdjustQuotaReservationAsync = missing ? null : (_, _) => throw new IOException("backend unavailable")
        };
        var result = await _h.RunAsync(request);
        Assert.Equal(DatabaseBackupStatus.Failed, result.Status);
        Assert.NotEqual(BackupPipelineReasons.QuotaExceeded, result.Failure!.ReasonCode);
        Assert.All(stores, store => Assert.Empty(store.Objects));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SqlServer_first_backup_size_decision_precedes_every_destination_and_a_refusal_deletes_the_kept_staged_copy(bool upload)
    {
        var stores = new[] { NewStorage(), NewStorage() };
        var calls = 0;
        var request = Request([Destination("local", stores[0], true), Destination("sftp", stores[1])], onFailure: StagingFailurePolicy.Keep) with
        {
            QuotaDecisionRequired = true,
            DecideQuotaAsync = (size, _) =>
            {
                calls++;
                Assert.Equal(PipelineHarness.BackupBytes.LongLength, size);
                Assert.All(stores, store => Assert.Empty(store.Objects));
                return Task.FromResult(upload);
            }
        };
        var result = await _h.RunAsync(request);
        Assert.Equal(1, calls);
        Assert.Equal(upload ? DatabaseBackupStatus.Succeeded : DatabaseBackupStatus.Failed, result.Status);
        if (upload) Assert.All(stores, store => Assert.Equal(PipelineHarness.BackupBytes, Assert.Single(store.Objects).Value));
        else
        {
            Assert.Equal(BackupPipelineReasons.QuotaExceeded, result.Failure!.ReasonCode);
            Assert.Equal(StagingCleanupStatus.Deleted, result.StagingCleanup.Status);
            Assert.All(stores, store => Assert.Empty(store.Objects));
        }
        Assert.Empty(_h.StagedFiles);
    }

    [Fact]
    public async Task First_backup_without_a_size_decision_channel_never_writes_a_destination()
    {
        var store = NewStorage();
        var result = await _h.RunAsync(Request([Destination("local", store, true)]) with { QuotaDecisionRequired = true });
        Assert.Equal(DatabaseBackupStatus.Failed, result.Status);
        Assert.NotEqual(BackupPipelineReasons.QuotaExceeded, result.Failure!.ReasonCode);
        Assert.Empty(store.Objects);
    }

    /// <summary>The agent upload ceiling is the aggregate of the agent's uploads only because a run writes its destinations one after another; this fails when they start to overlap.</summary>
    [Fact]
    public async Task Destinations_are_uploaded_one_after_another_never_at_the_same_time()
    {
        var running = 0;
        var highest = 0;
        var puts = 0;
        var stores = Enumerable.Range(0, 3).Select(_ => NewStorage()).ToArray();
        foreach (var store in stores)
            store.OnPut = async (_, _, _, ct) =>
            {
                highest = Math.Max(highest, Interlocked.Increment(ref running));
                Interlocked.Increment(ref puts);
                try { await Task.Delay(50, ct); }
                finally { Interlocked.Decrement(ref running); }
                throw new StorageException(StorageFailureKind.Io, "stop after measuring");
            };

        await _h.RunAsync(Request([Destination("local", stores[0], true), Destination("sftp", stores[1]), Destination("central", stores[2])]));

        Assert.Equal(3, puts);
        Assert.Equal(1, highest);
    }

    [Fact]
    public async Task Resume_after_a_pause_verifies_the_destination_that_finished_instead_of_failing_or_re_uploading_it()
    {
        using var pause = new CancellationTokenSource();
        var stores = new[] { NewStorage(), NewStorage() };
        stores[1].OnPut = (_, _, _, token) =>
        {
            pause.Cancel();
            token.ThrowIfCancellationRequested();
            throw new InvalidOperationException("The pause signal must cancel the open transfer.");
        };
        var adjustments = 0;
        var request = Request([Destination("central", stores[0], true), Destination("sftp", stores[1])], required: 2,
            maxBytes: PipelineHarness.BackupBytes.LongLength) with
        {
            AttemptId = Guid.NewGuid(), PauseToken = pause.Token, RecordCheckpointAsync = (_, _) => Task.CompletedTask,
            AdjustQuotaReservationAsync = (size, _) =>
            {
                Assert.Equal(PipelineHarness.BackupBytes.LongLength, size);
                adjustments++;
                return Task.FromResult(true);
            }
        };

        var paused = await _h.RunAsync(request);

        Assert.Equal(DatabaseBackupStatus.Paused, paused.Status);
        Assert.Equal(PipelineHarness.BackupBytes, Assert.Single(stores[0].Objects).Value);
        Assert.Empty(stores[1].Objects);

        // Storage refuses to overwrite: the first destination's object from before the pause is verified, never rewritten.
        stores[1].OnPut = null;
        var resumed = await _h.RunAsync(request with { ResumeTransfer = true, PauseToken = default });

        Assert.Equal(DatabaseBackupStatus.Succeeded, resumed.Status);
        Assert.Equal(2, adjustments);
        Assert.All(resumed.Destinations, destination => Assert.Equal(BackupDestinationState.Verified, destination.State));
        Assert.Equal(2, resumed.Destinations.Count);
        Assert.All(stores, store => Assert.Equal(PipelineHarness.BackupBytes, Assert.Single(store.Objects).Value));
    }

    [Fact]
    public async Task Resume_denied_a_new_reservation_does_not_write_remaining_destinations()
    {
        using var pause = new CancellationTokenSource();
        var stores = new[] { NewStorage(), NewStorage() };
        stores[1].OnPut = (_, _, _, token) =>
        {
            pause.Cancel();
            token.ThrowIfCancellationRequested();
            throw new InvalidOperationException();
        };
        var adjustments = 0;
        var request = Request([Destination("local", stores[0], true), Destination("central", stores[1])], required: 2,
            maxBytes: PipelineHarness.BackupBytes.LongLength) with
        {
            AttemptId = Guid.NewGuid(), PauseToken = pause.Token, RecordCheckpointAsync = (_, _) => Task.CompletedTask,
            AdjustQuotaReservationAsync = (_, _) => Task.FromResult(++adjustments == 1)
        };
        Assert.Equal(DatabaseBackupStatus.Paused, (await _h.RunAsync(request)).Status);
        stores[1].OnPut = null;
        var resumed = await _h.RunAsync(request with { ResumeTransfer = true, PauseToken = default });
        Assert.Equal(DatabaseBackupStatus.Failed, resumed.Status);
        Assert.Equal(BackupPipelineReasons.QuotaExceeded, resumed.Failure!.ReasonCode);
        Assert.Equal(2, adjustments);
        Assert.Single(stores[0].Objects);
        Assert.Empty(stores[1].Objects);
    }

    [Fact]
    public async Task One_engine_backup_becomes_three_verified_replicas_of_one_artifact()
    {
        var stores = new[] { NewStorage(), NewStorage(), NewStorage() };
        var destinations = new[] { Destination("central", stores[0], true), Destination("sftp", stores[1]), Destination("google-drive", stores[2]) };

        var result = await _h.RunAsync(Request(destinations, required: 2));

        Assert.Equal(DatabaseBackupStatus.Succeeded, result.Status);
        Assert.Single(_h.Provider.Requests);
        Assert.All(result.Destinations, destination => Assert.Equal(BackupDestinationState.Verified, destination.State));
        Assert.Equal(3, result.Destinations.Count);
        var artifact = result.Artifact!;
        Assert.All(result.Destinations, destination =>
        {
            Assert.Equal(artifact.Checksum, destination.Replica!.Checksum);
            Assert.Equal(artifact.SizeBytes, destination.Replica.SizeBytes);
        });
        // Every destination received the complete artifact, from a stream of its own.
        Assert.All(stores, store => Assert.Equal(PipelineHarness.BackupBytes, Assert.Single(store.Objects).Value));
        Assert.Equal(destinations.Select(d => d.ConnectionId), result.Destinations.Select(d => d.Destination.ConnectionId));
        Assert.Empty(_h.StagedFiles);
    }
    [Theory]
    [InlineData(false, true)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public async Task EngineAndProviderMatrixKeepsOneVerifiedArtifactAndChargesItsStoredSize(bool useSecondEngine, bool encrypted)
    {
        using var key = RSA.Create(4096);
        _h.Provider.Engine = useSecondEngine ? DatabaseEngineId.PostgreSql : DatabaseEngineId.MsSql;
        var stores = Enumerable.Range(0, 4).Select(_ => NewStorage()).ToArray();
        var destinations = new[] { Destination("local", stores[0], true), Destination("sftp", stores[1]), Destination("google-drive", stores[2]), Destination("central", stores[3]) };
        var original = Request(destinations, required: 4);
        var request = new DatabaseBackupPipelineRequest(_h.Provider.Engine, original.Connection, original.Credential, original.DatabaseName, original.Staging,
            original.Storage, original.StoragePrefix, original.Options, original.Overwrite)
        {
            Destinations = destinations, RequiredVerifiedReplicas = 4,
            Encryption = encrypted ? new ArtifactEncryption(true, [new BpeRecipient(BpeRecipientType.TenantWrap, 1, key)]) : null
        };
        var pipeline = new DatabaseBackupPipeline([_h.Provider], [_h.Storage], new EncryptingArtifactPreparer(),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<DatabaseBackupPipeline>.Instance);
        var result = await pipeline.RunFullBackupAsync(request, null, default);
        Assert.Equal(DatabaseBackupStatus.Succeeded, result.Status);
        Assert.Equal(_h.Provider.Engine, result.Source!.Instance.Engine);
        Assert.Single(_h.Provider.Requests);
        var copies = stores.Select(store => Assert.Single(store.Objects).Value).ToArray();
        Assert.All(copies, copy => Assert.Equal(copies[0], copy));
        Assert.All(result.Destinations, destination =>
        {
            Assert.Equal(BackupDestinationState.Verified, destination.State);
            Assert.Equal(copies[0].LongLength, destination.Replica!.SizeBytes);
            Assert.Equal(result.Artifact!.Checksum, destination.Replica.Checksum);
        });
        Assert.Equal(InMemoryStorage.Checksum(PipelineHarness.BackupBytes), result.SourceFile!.Checksum);
        if (encrypted)
        {
            Assert.NotEqual(result.SourceFile.Checksum, result.Artifact!.Checksum);
            Assert.EndsWith(".bpe", result.Artifact.FileName);
            using var plain = new MemoryStream();
            await BpeDecryptor.DecryptAsync(new MemoryStream(copies[0]), plain, key);
            Assert.Equal(PipelineHarness.BackupBytes, plain.ToArray());
        }
        else Assert.Equal(PipelineHarness.BackupBytes, copies[0]);
        Assert.Empty(_h.StagedFiles);
    }


    [Fact]
    public async Task The_staged_artifact_is_still_there_for_every_destination_and_removed_only_afterwards()
    {
        var stores = new[] { NewStorage(), NewStorage(), NewStorage() };
        var staged = new List<string[]>();
        foreach (var store in stores)
        {
            var inner = store;
            inner.OnPut = async (key, content, options, ct) =>
            {
                staged.Add(_h.StagedFiles);
                using var buffer = new MemoryStream();
                await content.CopyToAsync(buffer, ct);
                return new StorageObjectMetadata(new StorageLocation(inner.Id, key), buffer.Length, InMemoryStorage.Checksum(buffer.ToArray()), DateTimeOffset.UtcNow);
            };
            inner.OnVerify = (key, expected) => new StorageVerificationResult(new StorageLocation(inner.Id, key), StorageVerificationStatus.Verified,
                StorageVerificationMethod.ReadBack, expected.SizeBytes, expected.Checksum);
        }

        var result = await _h.RunAsync(Request([Destination("central", stores[0], true), Destination("sftp", stores[1]), Destination("google-drive", stores[2])]));

        Assert.Equal(DatabaseBackupStatus.Succeeded, result.Status);
        Assert.Equal(3, staged.Count);
        Assert.All(staged, files => Assert.Single(files));
        Assert.Empty(_h.StagedFiles);
    }

    [Fact]
    public async Task A_failing_primary_does_not_stop_the_secondary_and_the_run_keeps_its_artifact()
    {
        var primary = NewStorage();
        primary.OnPut = (_, _, _, _) => throw new StorageException(StorageFailureKind.Io, "primary down");
        var secondary = NewStorage();

        var result = await _h.RunAsync(Request([Destination("central", primary, true), Destination("sftp", secondary)]));

        Assert.Equal(DatabaseBackupStatus.Succeeded, result.Status);
        Assert.Equal(BackupDestinationState.Failed, result.Destinations[0].State);
        Assert.Equal(BackupPipelineReasons.StorageIoError, result.Destinations[0].Failure!.ReasonCode);
        Assert.False(result.Destinations[0].Uploaded);
        Assert.Equal(BackupDestinationState.Verified, result.Destinations[1].State);
        Assert.Same(result.Destinations[1].Replica, result.Replica);
        Assert.Empty(primary.Objects);
        Assert.Single(secondary.Objects);
    }

    [Fact]
    public async Task A_failing_secondary_does_not_touch_the_verified_primary()
    {
        var primary = NewStorage();
        var secondary = NewStorage();
        secondary.OnPut = (_, _, _, _) => throw new StorageException(StorageFailureKind.AccessDenied, "denied");

        var result = await _h.RunAsync(Request([Destination("central", primary, true), Destination("sftp", secondary)]));

        Assert.Equal(DatabaseBackupStatus.Succeeded, result.Status);
        Assert.Equal(BackupDestinationState.Verified, result.Destinations[0].State);
        Assert.Equal(BackupDestinationState.Failed, result.Destinations[1].State);
        Assert.Equal(BackupFailureCause.PermissionDenied, result.Destinations[1].Failure!.Cause);
        Assert.Single(primary.Objects);
    }

    [Fact]
    public async Task When_every_destination_fails_the_run_fails_with_the_primary_failure_and_still_reports_each_destination()
    {
        var stores = new[] { NewStorage(), NewStorage(), NewStorage() };
        stores[0].OnPut = (_, _, _, _) => throw new StorageException(StorageFailureKind.AccessDenied, "denied");
        stores[1].OnPut = (_, _, _, _) => throw new StorageException(StorageFailureKind.Io, "io");
        stores[2].OnPut = (_, _, _, _) => throw new StorageException(StorageFailureKind.Io, "io");

        var result = await _h.RunAsync(Request([Destination("central", stores[0], true), Destination("sftp", stores[1]), Destination("google-drive", stores[2])]));

        Assert.Equal(DatabaseBackupStatus.Failed, result.Status);
        Assert.Equal(BackupFailureCause.PermissionDenied, result.Failure!.Cause);
        Assert.Null(result.Replica);
        Assert.All(result.Destinations, destination => Assert.Equal(BackupDestinationState.Failed, destination.State));
        Assert.Single(_h.Provider.Requests);
    }

    [Fact]
    public async Task A_destination_that_times_out_fails_alone()
    {
        var slow = NewStorage();
        slow.OnPut = async (_, _, _, ct) =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            throw new InvalidOperationException("unreachable");
        };
        var fine = NewStorage();

        var result = await _h.RunAsync(Request([Destination("sftp", slow, true), Destination("central", fine)], timeout: TimeSpan.FromMilliseconds(150)));

        Assert.Equal(DatabaseBackupStatus.Succeeded, result.Status);
        var timedOut = result.Destinations[0];
        Assert.Equal(BackupDestinationState.Failed, timedOut.State);
        Assert.Equal(BackupPipelineReasons.DestinationTimeout, timedOut.Failure!.ReasonCode);
        Assert.Equal(BackupFailureCause.Timeout, timedOut.Failure.Cause);
        Assert.Equal(BackupDestinationState.Verified, result.Destinations[1].State);
    }

    [Fact]
    public async Task Cancelling_after_a_verified_copy_publishes_it_and_marks_the_rest_cancelled_without_deleting_it()
    {
        using var cancel = new CancellationTokenSource();
        var first = NewStorage();
        var second = NewStorage();
        second.OnPut = async (_, _, _, ct) =>
        {
            await cancel.CancelAsync();
            ct.ThrowIfCancellationRequested();
            throw new InvalidOperationException("unreachable");
        };
        var third = NewStorage();

        var result = await _h.RunAsync(Request([Destination("central", first, true), Destination("sftp", second), Destination("google-drive", third)]), cancel.Token);

        Assert.Equal(DatabaseBackupStatus.Succeeded, result.Status);
        Assert.Equal(BackupDestinationState.Verified, result.Destinations[0].State);
        Assert.Equal(BackupDestinationState.Cancelled, result.Destinations[1].State);
        Assert.Equal(BackupDestinationState.Cancelled, result.Destinations[2].State);
        Assert.Empty(third.Objects);
        Assert.Single(first.Objects);
    }

    [Fact]
    public async Task Cancelling_before_any_copy_exists_cancels_the_run()
    {
        using var cancel = new CancellationTokenSource();
        var only = NewStorage();
        only.OnPut = async (_, _, _, ct) =>
        {
            await cancel.CancelAsync();
            ct.ThrowIfCancellationRequested();
            throw new InvalidOperationException("unreachable");
        };

        var result = await _h.RunAsync(Request([Destination("central", only, true), Destination("sftp", NewStorage())]), cancel.Token);

        Assert.Equal(DatabaseBackupStatus.Cancelled, result.Status);
        Assert.Null(result.Replica);
        Assert.Empty(_h.StagedFiles);
    }

    [Fact]
    public async Task A_checksum_mismatch_on_one_destination_fails_it_removes_its_object_and_leaves_the_others()
    {
        var good = NewStorage();
        var bad = NewStorage();
        bad.OnVerify = (key, expected) => new StorageVerificationResult(new StorageLocation(bad.Id, key), StorageVerificationStatus.ChecksumMismatch,
            StorageVerificationMethod.ReadBack, expected.SizeBytes, ContentChecksum.Sha256(new byte[32]));

        var result = await _h.RunAsync(Request([Destination("central", good, true), Destination("sftp", bad)]));

        Assert.Equal(DatabaseBackupStatus.Succeeded, result.Status);
        var failed = result.Destinations[1];
        Assert.Equal(BackupDestinationState.Failed, failed.State);
        Assert.Equal(BackupPipelineReasons.ReplicaChecksumMismatch, failed.Failure!.ReasonCode);
        Assert.Equal(BackupFailureKind.ReplicaVerificationFailed, failed.Failure.Kind);
        Assert.True(failed.Uploaded);
        Assert.False(failed.ObjectMayRemain);
        Assert.Empty(bad.Objects);
        Assert.Single(good.Objects);
    }

    [Fact]
    public async Task An_unverified_object_that_cannot_be_removed_is_reported_as_possibly_remaining()
    {
        var bad = NewStorage();
        bad.OnVerify = (key, expected) => new StorageVerificationResult(new StorageLocation(bad.Id, key), StorageVerificationStatus.Missing,
            StorageVerificationMethod.ReadBack, null, null);
        bad.OnDelete = _ => throw new StorageException(StorageFailureKind.Io, "cannot delete");

        var result = await _h.RunAsync(Request([Destination("central", NewStorage(), true), Destination("sftp", bad)]));

        var failed = result.Destinations[1];
        Assert.Equal(BackupDestinationState.Failed, failed.State);
        Assert.True(failed.ObjectMayRemain);
        Assert.NotNull(failed.Key);
        Assert.Contains(result.CleanupFailures, failure => failure.ReasonCode == BackupPipelineReasons.ReplicaCleanupFailed);
    }

    [Fact]
    public async Task A_destination_this_agent_cannot_reach_is_reported_failed_not_skipped()
    {
        var missing = new BackupPipelineDestination(new StorageProviderId("central"), null, Guid.NewGuid(), false);

        var result = await _h.RunAsync(Request([Destination("sftp", NewStorage(), true), missing]));

        Assert.Equal(DatabaseBackupStatus.Succeeded, result.Status);
        Assert.Equal(BackupDestinationState.Verified, result.Destinations[0].State);
        Assert.Equal(BackupDestinationState.Failed, result.Destinations[1].State);
        Assert.Equal(BackupPipelineReasons.StorageNotAvailable, result.Destinations[1].Failure!.ReasonCode);
    }

    [Fact]
    public async Task A_backup_that_can_never_reach_the_required_copies_is_refused_before_the_engine_runs()
    {
        var missing = new BackupPipelineDestination(new StorageProviderId("central"), null, Guid.NewGuid(), false);

        var result = await _h.RunAsync(Request([Destination("sftp", NewStorage(), true), missing], required: 2));

        Assert.Equal(DatabaseBackupStatus.Failed, result.Status);
        Assert.Equal(BackupPipelineReasons.StorageNotAvailable, result.Failure!.ReasonCode);
        Assert.Empty(_h.Provider.Requests);
    }

    [Fact]
    public async Task A_staged_artifact_that_changed_is_not_sent_to_a_later_destination()
    {
        var first = NewStorage();
        var second = NewStorage();
        first.OnPut = async (key, content, options, ct) =>
        {
            using var buffer = new MemoryStream();
            await content.CopyToAsync(buffer, ct);
            // Tamper with the shared staged file between destinations.
            var staged = Directory.GetFiles(_h.StagingDirectory).Single();
            await File.AppendAllTextAsync(staged, "tampered", ct);
            return new StorageObjectMetadata(new StorageLocation(first.Id, key), buffer.Length, InMemoryStorage.Checksum(buffer.ToArray()), DateTimeOffset.UtcNow);
        };
        first.OnVerify = (key, expected) => new StorageVerificationResult(new StorageLocation(first.Id, key), StorageVerificationStatus.Verified,
            StorageVerificationMethod.ReadBack, expected.SizeBytes, expected.Checksum);

        var result = await _h.RunAsync(Request([Destination("central", first, true), Destination("sftp", second)]));

        Assert.Equal(BackupDestinationState.Verified, result.Destinations[0].State);
        Assert.Equal(BackupDestinationState.Failed, result.Destinations[1].State);
        Assert.Equal(BackupPipelineReasons.StagedFileChanged, result.Destinations[1].Failure!.ReasonCode);
        Assert.Empty(second.Objects);
    }
}
