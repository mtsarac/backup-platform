using System.Reflection;
using System.Text.Json;
using BackupPlatform.Application.Agents;
using BackupPlatform.Application.Backups;
using BackupPlatform.Application.Lists;
using BackupPlatform.Application.Restores;
using BackupPlatform.Contracts.Backups;
using BackupPlatform.Contracts.Restores;
using BackupPlatform.Domain.Backups;
using BackupPlatform.Domain.Identity;
using BackupPlatform.Domain.Restores;
using static BackupPlatform.UnitTests.RestoreFixtures;

namespace BackupPlatform.UnitTests;

public sealed class RestoreServiceTests
{
    private static readonly TenantId Tenant = TenantId.New();
    private static readonly Guid ArtifactId = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");
    private static readonly Guid AgentGuid = Guid.Parse("bbbbbbbb-0000-0000-0000-000000000002");
    private static readonly Guid ReplicaGuid = Guid.Parse("cccccccc-0000-0000-0000-000000000003");
    private static readonly Guid AttemptId = Guid.Parse("dddddddd-0000-0000-0000-000000000004");
    private static readonly Guid LeaseToken = Guid.Parse("eeeeeeee-0000-0000-0000-000000000005");
    private static readonly Guid User = Guid.Parse("ffffffff-0000-0000-0000-000000000006");
    private static readonly string GenericReason = "The restore could not complete because of an internal error.";

    private sealed class Harness
    {
        public Harness(RestoreExecutionOptions? options = null)
        {
            Options = options ?? new RestoreExecutionOptions();
            Service = new RestoreService(Store, Store, Options, Clock);
        }

        public FakeRestoreStore Store { get; } = new();
        public RestoreClock Clock { get; } = new(Now.AddMinutes(7));
        public RestoreExecutionOptions Options { get; }
        public RestoreService Service { get; }
    }

    private static StartRestoreRequest Request() => new(AgentGuid, new RestoreTargetRequest("sql01.corp.local", 1433, false, "sql-cred_1"), "Sales_Restored");

    private static readonly Guid JobGuid = Guid.Parse("12121212-0000-0000-0000-000000000001");
    private static readonly Guid PrecheckGuid = Guid.Parse("13131313-0000-0000-0000-000000000002");

    private static StartChainRestoreRequest ChainRequest(string? mode = null, string? confirm = null, string databaseName = "Sales_Restored") =>
        new(PrecheckGuid, AgentGuid, new RestoreTargetRequest("sql01.corp.local", 1433, false, "sql-cred_1"), databaseName, mode, confirm);

    private static AgentIdentity Identity() => new(new AgentId(AgentGuid), Tenant, Guid.Parse("99999999-0000-0000-0000-000000000009"), 3);

    private static RestoreOperation Terminal(RestoreCompletion completion)
    {
        var operation = Running(out var token);
        operation.Complete(token, Now.AddMinutes(1), completion);
        return operation;
    }

    private static RestoreTaskResult SampleResult() => new()
    {
        PreCheck = [new RestorePreCheckItemResult("disk-space", "Passed", "ok", "There is enough space.")],
        Warnings = [new RestoreWarningResult("W-1", "A warning.")],
        FileMappings = [new RestoreFileMappingResult { LogicalName = "Sales", TargetPhysicalName = "/data/Sales_Restored.mdf", SizeBytes = 10 }],
        ChecksumVerified = true,
        BackupVerified = true,
        DatabaseState = "ONLINE"
    };

    private static RestoreTaskCompletionRequest SuccessRequest(RestoreTaskResult? result = null) =>
        new() { LeaseToken = LeaseToken, Status = "Succeeded", TargetState = "Online", Result = result };

    private static RestoreOperation SucceededWithResult()
    {
        var completion = RestoreInputValidation.ToCompletion(SuccessRequest(SampleResult()));
        return Terminal(completion);
    }


    [Fact]
    public async Task ACreatedRestoreIsStartedAndReturnedWithoutItsResult()
    {
        var h = new Harness();
        var operation = Queued();
        h.Store.OnCreate = _ => new RestoreCreateResult(RestoreCreateOutcome.Created, operation);

        var result = await h.Service.StartAsync(Tenant, ArtifactId, "key-1", User, Request(), default);

        Assert.Equal(RestoreStartOutcome.Started, result.Outcome);
        Assert.Equal(operation.Id, result.Restore!.Id);
        Assert.Equal(RestoreStatus.Pending, result.Restore.Status);
        Assert.Null(result.Restore.Result);
        Assert.Null(result.Code);
        Assert.Null(result.Detail);
        Assert.Null(result.Message);
    }

    [Fact]
    public async Task AReplayedRestoreReturnsTheOriginalOperation()
    {
        var h = new Harness();
        var operation = SucceededWithResult();
        h.Store.OnCreate = _ => new RestoreCreateResult(RestoreCreateOutcome.Replayed, operation);

        var result = await h.Service.StartAsync(Tenant, ArtifactId, "key-1", User, Request(), default);

        Assert.Equal(RestoreStartOutcome.Replayed, result.Outcome);
        Assert.Equal(operation.Id, result.Restore!.Id);
        Assert.Equal(RestoreStatus.Succeeded, result.Restore.Status);
        Assert.Null(result.Restore.Result);
        Assert.Null(result.Code);
        Assert.Null(result.Message);
    }

    [Theory]
    [InlineData(RestoreCreateOutcome.ArtifactNotFound, RestoreStartOutcome.ArtifactNotFound)]
    [InlineData(RestoreCreateOutcome.AgentNotFound, RestoreStartOutcome.AgentNotFound)]
    public async Task ANotFoundOutcomeCarriesNoCodeAndNoMessage(RestoreCreateOutcome created, RestoreStartOutcome expected)
    {
        var h = new Harness();
        h.Store.OnCreate = _ => new RestoreCreateResult(created);

        var result = await h.Service.StartAsync(Tenant, ArtifactId, "key-1", User, Request(), default);

        Assert.Equal(expected, result.Outcome);
        Assert.Null(result.Restore);
        Assert.Null(result.Code);
        Assert.Null(result.Detail);
        Assert.Null(result.Message);
    }

    [Theory]
    [InlineData(RestoreCreateOutcome.AgentNotActive, RestoreStartOutcome.AgentNotActive, "agent_cannot_restore", "agent_not_active", "not active")]
    [InlineData(RestoreCreateOutcome.AgentCannotRestore, RestoreStartOutcome.AgentCannotRestore, "agent_cannot_restore", "capability_not_supported", "restore")]
    [InlineData(RestoreCreateOutcome.IdempotencyConflict, RestoreStartOutcome.IdempotencyConflict, "idempotency_conflict", null, "Idempotency-Key")]
    public async Task ARefusedStartCarriesItsCodeItsDetailAndItsMessage(RestoreCreateOutcome created, RestoreStartOutcome expected, string code, string? detail, string messageFragment)
    {
        var h = new Harness();
        h.Store.OnCreate = _ => new RestoreCreateResult(created);

        var result = await h.Service.StartAsync(Tenant, ArtifactId, "key-1", User, Request(), default);

        Assert.Equal(expected, result.Outcome);
        Assert.Equal(code, result.Code);
        Assert.Equal(detail, result.Detail);
        Assert.Contains(messageFragment, result.Message);
        Assert.Null(result.Restore);
    }

    public static TheoryData<RestoreSourceRejection, string> RejectionCodes => new()
    {
        { RestoreSourceRejection.ReplicaNotFound, "replica_not_found" },
        { RestoreSourceRejection.ReplicaNotRestorable, "replica_not_restorable" },
        { RestoreSourceRejection.ReplicaNotVerified, "replica_not_verified" },
        { RestoreSourceRejection.ChecksumUnavailable, "checksum_unavailable" },
        { RestoreSourceRejection.BackupTypeUnsupported, "backup_type_unsupported" },
        { RestoreSourceRejection.AgentTransferRequired, "agent_transfer_required" },
        { RestoreSourceRejection.NoAccessibleReplica, "no_accessible_replica" }
    };

    [Theory]
    [MemberData(nameof(RejectionCodes))]
    public async Task ARejectedSourceIsReportedWithItsSnakeCaseCodeAndItsFixedMessage(RestoreSourceRejection rejection, string code)
    {
        var h = new Harness();
        h.Store.OnCreate = _ => new RestoreCreateResult(RestoreCreateOutcome.SourceRejected, Rejection: rejection);

        var result = await h.Service.StartAsync(Tenant, ArtifactId, "key-1", User, Request(), default);

        Assert.Equal(RestoreStartOutcome.SourceRejected, result.Outcome);
        Assert.Equal(code, result.Code);
        Assert.Equal(RestoreService.RejectionMessage(rejection), result.Message);
        Assert.Null(result.Detail);
        Assert.Null(result.Restore);
    }

    [Fact]
    public void EveryRejectionHasItsOwnNonEmptyMessage()
    {
        var rejections = Enum.GetValues<RestoreSourceRejection>();
        var messages = rejections.Select(RestoreService.RejectionMessage).ToArray();

        Assert.All(messages, message => Assert.False(string.IsNullOrWhiteSpace(message)));
        Assert.Equal(messages.Length, messages.Distinct().Count());
    }

    [Fact]
    public void AnAgentTransferRejectionExplainsThatTransferringBetweenAgentsIsNotSupported()
    {
        var message = RestoreService.RejectionMessage(RestoreSourceRejection.AgentTransferRequired);
        Assert.Contains("Transferring a backup between agents is not supported", message);
        Assert.Contains("central storage", message);
    }


    [Fact]
    public void AnUnknownRejectionFallsBackToTheNoAccessibleReplicaMessage() =>
        Assert.Equal(RestoreService.RejectionMessage(RestoreSourceRejection.NoAccessibleReplica), RestoreService.RejectionMessage((RestoreSourceRejection)99));


    [Fact]
    public async Task TheStoreReceivesAFullyValidatedCommand()
    {
        var h = new Harness();
        var request = Request() with { ReplicaId = ReplicaGuid, Options = new RestoreOptionsRequest(TerminateActiveConnections: true, VerifyBackup: false) };

        await h.Service.StartAsync(Tenant, ArtifactId, "key-123", User, request, default);

        var command = Assert.Single(h.Store.Created);
        var validated = RestoreInputValidation.Validate(ArtifactId, request);
        Assert.Equal(Tenant, command.TenantId);
        Assert.Equal(ArtifactId, command.ArtifactId);
        Assert.Equal(ReplicaGuid, command.ReplicaId);
        Assert.Equal(new AgentId(AgentGuid), command.AgentId);
        Assert.Equal(new RestoreTarget("sql01.corp.local", 1433, false, "sql-cred_1", true, false), command.Target);
        Assert.Equal("Sales_Restored", command.DatabaseName);
        Assert.Equal(RestoreMode.NewDatabase, command.Mode);
        Assert.False(command.OverwriteConfirmed);
        Assert.Equal(new RestoreOptions(true, true, false), command.Options);
        Assert.Equal("key-123", command.IdempotencyKey);
        Assert.Equal(validated.Fingerprint, command.RequestFingerprint);
        Assert.Equal(User, command.RequestedByUserId);
        Assert.Equal(h.Clock.GetUtcNow(), command.Now);
    }

    [Fact]
    public async Task AnOmittedReplicaIsPassedAsNullSoTheStoreChoosesOne()
    {
        var h = new Harness();
        await h.Service.StartAsync(Tenant, ArtifactId, "key-1", null, Request(), default);

        var command = Assert.Single(h.Store.Created);
        Assert.Null(command.ReplicaId);
        Assert.Null(command.RequestedByUserId);
    }

    [Fact]
    public async Task AConfirmedReplaceReachesTheStoreAsAConfirmedOverwrite()
    {
        var h = new Harness();
        await h.Service.StartAsync(Tenant, ArtifactId, "key-1", User, Request() with { Mode = "replaceexistingdatabase", ConfirmOverwrite = "Sales_Restored" }, default);

        var command = Assert.Single(h.Store.Created);
        Assert.Equal(RestoreMode.ReplaceExistingDatabase, command.Mode);
        Assert.True(command.OverwriteConfirmed);
    }

    [Fact]
    public async Task TheCommandCarriesTheBackendClockAtTheMomentOfTheCall()
    {
        var h = new Harness();
        await h.Service.StartAsync(Tenant, ArtifactId, "key-1", User, Request(), default);
        h.Clock.Advance(TimeSpan.FromMinutes(3));
        await h.Service.StartAsync(Tenant, ArtifactId, "key-2", User, Request(), default);

        Assert.Equal(2, h.Store.Created.Count);
        Assert.Equal(Now.AddMinutes(7), h.Store.Created[0].Now);
        Assert.Equal(Now.AddMinutes(10), h.Store.Created[1].Now);
    }

    [Fact]
    public async Task TheSameRequestUnderDifferentKeysHasTheSameFingerprint()
    {
        var h = new Harness();
        await h.Service.StartAsync(Tenant, ArtifactId, "key-1", User, Request(), default);
        await h.Service.StartAsync(Tenant, ArtifactId, "key-2", User, Request(), default);
        await h.Service.StartAsync(Tenant, ArtifactId, "key-3", User, Request() with { DatabaseName = "Other" }, default);

        Assert.Equal(h.Store.Created[0].RequestFingerprint, h.Store.Created[1].RequestFingerprint);
        Assert.NotEqual(h.Store.Created[0].RequestFingerprint, h.Store.Created[2].RequestFingerprint);
    }

    [Fact]
    public async Task AnInvalidIdempotencyKeyIsRefusedBeforeTheStoreIsAsked()
    {
        var h = new Harness();
        foreach (var key in new string?[] { null, "", " ", "has space", new string('k', 129), "schlüssel", "scheduled-1", "SCHEDULED-1", "tab\tkey" })
        {
            await Assert.ThrowsAsync<ArgumentException>(() => h.Service.StartAsync(Tenant, ArtifactId, key!, User, Request(), default));
        }
        Assert.Empty(h.Store.Calls);
    }

    [Fact]
    public async Task AKeyOfTheMaximumLengthIsAccepted()
    {
        var h = new Harness();
        await h.Service.StartAsync(Tenant, ArtifactId, new string('k', 128), User, Request(), default);
        Assert.Single(h.Store.Created);
    }

    [Fact]
    public async Task AnInvalidKeyIsReportedBeforeAnInvalidRequest()
    {
        var h = new Harness();
        var request = Request() with { DatabaseName = "master" };
        await Assert.ThrowsAsync<ArgumentException>(() => h.Service.StartAsync(Tenant, ArtifactId, "", User, request, default));
        Assert.Empty(h.Store.Calls);
    }

    public static TheoryData<Guid, StartRestoreRequest, string, string> InvalidStartRequests => new()
    {
        { ArtifactId, Request() with { DatabaseName = "" }, "databaseName", "invalid_value" },
        { ArtifactId, Request() with { Mode = "ReplaceExistingDatabase" }, "confirmOverwrite", "confirmation_required" },
        { Guid.Empty, Request(), "artifactId", "invalid_value" }
    };

    [Theory]
    [MemberData(nameof(InvalidStartRequests))]
    public async Task AnInvalidRequestIsRefusedWithTheOffendingFieldAndTheStoreIsNotAsked(Guid artifactId, StartRestoreRequest request, string field, string code)
    {
        var h = new Harness();
        var failure = await Assert.ThrowsAsync<InvalidRestoreRequestException>(() => h.Service.StartAsync(Tenant, artifactId, "key-1", User, request, default));

        Assert.Equal(field, failure.Field);
        Assert.Equal(code, failure.Code);
        Assert.Empty(h.Store.Calls);
    }

    [Fact]
    public async Task ANullRequestIsAProgrammingErrorAndTheStoreIsNotAsked()
    {
        var h = new Harness();
        await Assert.ThrowsAsync<ArgumentNullException>(() => h.Service.StartAsync(Tenant, ArtifactId, "key-1", User, null!, default));
        Assert.Empty(h.Store.Calls);
    }


    [Fact]
    public async Task GettingARestoreReturnsTheDetailViewWithItsResult()
    {
        var h = new Harness();
        var operation = SucceededWithResult();
        h.Store.OnGet = (_, _) => operation;

        var view = await h.Service.GetAsync(Tenant, operation.Id, default);

        Assert.Equal((Tenant, operation.Id), Assert.Single(h.Store.Gets));
        Assert.Equal(operation.Id, view!.Id);
        Assert.NotNull(view.Result);
        Assert.True(view.Result.ChecksumVerified);
        Assert.Equal("ONLINE", view.Result.DatabaseState);
        Assert.Equal("disk-space", Assert.Single(view.Result.PreCheck).CheckId);
    }

    [Fact]
    public async Task GettingAnUnknownRestoreReturnsNull()
    {
        var h = new Harness();
        Assert.Null(await h.Service.GetAsync(Tenant, Guid.NewGuid(), default));
    }

    [Fact]
    public async Task CancellingAsksTheStoreWithTheClockAndReturnsTheDetailView()
    {
        var h = new Harness();
        var operation = Queued();
        var id = operation.Id;
        h.Store.OnCancel = (_, _, now) =>
        {
            operation.RequestCancellation(now);
            return operation;
        };

        var view = await h.Service.CancelAsync(Tenant, id, default);

        Assert.Equal((Tenant, id, Now.AddMinutes(7)), Assert.Single(h.Store.Cancellations));
        Assert.Equal(RestoreStatus.Cancelled, view!.Status);
        Assert.Equal(RestoreFailureCodes.Cancelled, view.FailureCode);
        Assert.Equal(RestoreTargetState.NotModified, view.TargetState);
        Assert.False(view.ReplicaPinned);
    }

    [Fact]
    public async Task CancellingAnUnknownRestoreReturnsNull()
    {
        var h = new Harness();
        Assert.Null(await h.Service.CancelAsync(Tenant, Guid.NewGuid(), default));
        Assert.Single(h.Store.Cancellations);
    }

    [Fact]
    public async Task TheCancelViewIncludesTheResultOfAnAlreadyFinishedRestore()
    {
        var h = new Harness();
        var operation = SucceededWithResult();
        h.Store.OnCancel = (_, _, _) => operation;

        var view = await h.Service.CancelAsync(Tenant, operation.Id, default);

        Assert.Equal(RestoreStatus.Succeeded, view!.Status);
        Assert.NotNull(view.Result);
    }


    [Fact]
    public async Task ListingPassesTheFiltersThroughUnchanged()
    {
        var h = new Harness();
        var list = new ListQuery(Page: 2, PageSize: 10, Search: "sales", SortField: "target", Direction: SortDirection.Desc);
        await h.Service.ListAsync(Tenant, new RestoreQuery(list, RestoreStatus.Running, ArtifactId, AgentGuid, Purpose: null), default);

        var (_, query) = Assert.Single(h.Store.Lists);
        Assert.Equal(RestoreStatus.Running, query.Status);
        Assert.Equal(ArtifactId, query.ArtifactId);
        Assert.Equal(AgentGuid, query.AgentId);
        Assert.Equal(list, query.List);
        Assert.Null(query.Purpose);
    }

    [Fact]
    public async Task ListingMapsEveryItemWithoutItsResultAndKeepsTheStoresPaging()
    {
        var h = new Harness();
        var finished = SucceededWithResult();
        var pending = Queued();
        h.Store.OnList = (_, _) => new RestorePage([finished, pending], 42, 2, 25);

        var page = await h.Service.ListAsync(Tenant, new RestoreQuery(new ListQuery(Page: 2, PageSize: 25)), default);

        Assert.Equal(42, page.TotalCount);
        Assert.Equal(2, page.Page);
        Assert.Equal(25, page.PageSize);
        Assert.Equal(new[] { finished.Id, pending.Id }, page.Items.Select(item => item.Id).ToArray());
        Assert.All(page.Items, item => Assert.Null(item.Result));
        Assert.Equal(RestoreStatus.Succeeded, page.Items[0].Status);
        Assert.Equal(RestoreStatus.Pending, page.Items[1].Status);
    }

    [Fact]
    public async Task AnEmptyPageIsAnEmptyView()
    {
        var h = new Harness();
        var page = await h.Service.ListAsync(Tenant, new RestoreQuery(new ListQuery()), default);
        Assert.Empty(page.Items);
        Assert.Equal(0, page.TotalCount);
    }


    [Fact]
    public async Task ClaimingPassesTheIdentityTheClockAndTheConfiguredDurations()
    {
        var h = new Harness(new RestoreExecutionOptions { LeaseDuration = TimeSpan.FromSeconds(45), UnclaimedExpiry = TimeSpan.FromHours(2) });
        var identity = Identity();

        var snapshot = await h.Service.ClaimAsync(identity, default);

        Assert.Null(snapshot);
        var claim = Assert.Single(h.Store.Claims);
        Assert.Equal(identity.TenantId, claim.Tenant);
        Assert.Equal(identity.AgentId, claim.Agent);
        Assert.Equal(Now.AddMinutes(7), claim.Now);
        Assert.Equal(TimeSpan.FromSeconds(45), claim.Lease);
        Assert.Equal(TimeSpan.FromHours(2), claim.UnclaimedExpiry);
    }

    [Fact]
    public async Task ClaimingWithTheDefaultOptionsUsesTheBackupLeaseAndOneHour()
    {
        var h = new Harness();
        await h.Service.ClaimAsync(Identity(), default);

        var claim = Assert.Single(h.Store.Claims);
        Assert.Equal(BackupOrchestrator.LeaseDuration, claim.Lease);
        Assert.Equal(TimeSpan.FromHours(1), claim.UnclaimedExpiry);
    }

    [Fact]
    public async Task AClaimedRestoreIsReturnedAsATaskSnapshot()
    {
        var h = new Harness();
        var (operation, _, claim) = Claimed();
        h.Store.ClaimResult = claim;

        var snapshot = await h.Service.ClaimAsync(Identity(), default);

        Assert.Equal(operation.Id, snapshot!.OperationId);
        Assert.Equal(claim.Attempt.Id, snapshot.AttemptId);
    }

    [Fact]
    public async Task StartingPassesTheIdentityTheTokenTheMetadataTheClockAndTheLease()
    {
        var h = new Harness();
        var outcome = new RestoreLeaseOutcome(BackupMutationResult.Accepted, Now.AddMinutes(9), true);
        h.Store.StartResult = outcome;
        var identity = Identity();

        var result = await h.Service.StartAttemptAsync(identity, AttemptId, new BackupTaskStartRequest { LeaseToken = LeaseToken, SoftwareVersion = "2.1", ProtocolVersion = "1.0", Platform = "Linux" }, default);

        Assert.Equal(outcome, result);
        var (command, lease) = Assert.Single(h.Store.Starts);
        Assert.Equal(identity.TenantId, command.TenantId);
        Assert.Equal(identity.AgentId, command.AgentId);
        Assert.Equal(AttemptId, command.AttemptId);
        Assert.Equal(LeaseToken, command.LeaseToken);
        Assert.Equal(Now.AddMinutes(7), command.Now);
        Assert.Equal("2.1", command.SoftwareVersion);
        Assert.Equal("1.0", command.ProtocolVersion);
        Assert.Equal("Linux", command.Platform);
        Assert.Equal(h.Options.LeaseDuration, lease);
    }

    [Fact]
    public async Task AMalformedStartIsRefusedBeforeTheStoreIsAsked()
    {
        var h = new Harness();
        await Assert.ThrowsAsync<ArgumentException>(() => h.Service.StartAttemptAsync(Identity(), AttemptId,
            new BackupTaskStartRequest { LeaseToken = Guid.Empty, SoftwareVersion = "2.1", ProtocolVersion = "1.0", Platform = "Linux" }, default));
        await Assert.ThrowsAsync<ArgumentException>(() => h.Service.StartAttemptAsync(Identity(), AttemptId,
            new BackupTaskStartRequest { LeaseToken = LeaseToken, SoftwareVersion = "", ProtocolVersion = "1.0", Platform = "Linux" }, default));
        Assert.Empty(h.Store.Calls);
    }

    [Fact]
    public async Task RenewingPassesTheIdentityTheTokenTheClockAndTheLease()
    {
        var h = new Harness(new RestoreExecutionOptions { LeaseDuration = TimeSpan.FromSeconds(90) });
        var outcome = new RestoreLeaseOutcome(BackupMutationResult.Accepted, Now.AddMinutes(9), false);
        h.Store.RenewResult = outcome;
        var identity = Identity();

        var result = await h.Service.RenewLeaseAsync(identity, AttemptId, new BackupTaskLeaseRequest { LeaseToken = LeaseToken }, default);

        Assert.Equal(outcome, result);
        var (command, lease) = Assert.Single(h.Store.Renewals);
        Assert.Equal(new RestoreLeaseCommand(identity.TenantId, identity.AgentId, AttemptId, LeaseToken, Now.AddMinutes(7)), command);
        Assert.Equal(TimeSpan.FromSeconds(90), lease);
    }

    [Fact]
    public async Task RenewingWithoutATokenIsRefusedBeforeTheStoreIsAsked()
    {
        var h = new Harness();
        await Assert.ThrowsAsync<ArgumentException>(() => h.Service.RenewLeaseAsync(Identity(), AttemptId, new BackupTaskLeaseRequest { LeaseToken = Guid.Empty }, default));
        Assert.Empty(h.Store.Calls);
    }

    [Fact]
    public async Task ReportingProgressPassesTheStagePercentAndTheCommand()
    {
        var h = new Harness();
        h.Store.ProgressResult = BackupMutationResult.Conflict;
        var identity = Identity();

        var result = await h.Service.ReportProgressAsync(identity, AttemptId, new BackupTaskProgressRequest { LeaseToken = LeaseToken, Stage = RestoreStages.Restoring, Percent = 37.5 }, default);

        Assert.Equal(BackupMutationResult.Conflict, result);
        var (command, progress) = Assert.Single(h.Store.Progresses);
        Assert.Equal(new RestoreLeaseCommand(identity.TenantId, identity.AgentId, AttemptId, LeaseToken, Now.AddMinutes(7)), command);
        Assert.Equal(new RestoreProgress(RestoreStages.Restoring, 37.5), progress);
    }

    [Fact]
    public async Task ReportingProgressWithoutAPercentPassesNull()
    {
        var h = new Harness();
        await h.Service.ReportProgressAsync(Identity(), AttemptId, new BackupTaskProgressRequest { LeaseToken = LeaseToken, Stage = RestoreStages.Preparing }, default);
        Assert.Null(Assert.Single(h.Store.Progresses).Progress.Percent);
    }

    [Theory]
    [InlineData("Completed", 10.0)]
    [InlineData("Nope", 10.0)]
    [InlineData(RestoreStages.Restoring, 101.0)]
    [InlineData(RestoreStages.Restoring, double.NaN)]
    public async Task MalformedProgressIsRefusedBeforeTheStoreIsAsked(string stage, double percent)
    {
        var h = new Harness();
        await Assert.ThrowsAsync<ArgumentException>(() => h.Service.ReportProgressAsync(Identity(), AttemptId, new BackupTaskProgressRequest { LeaseToken = LeaseToken, Stage = stage, Percent = percent }, default));
        await Assert.ThrowsAsync<ArgumentException>(() => h.Service.ReportProgressAsync(Identity(), AttemptId, new BackupTaskProgressRequest { LeaseToken = Guid.Empty, Stage = RestoreStages.Restoring }, default));
        Assert.Empty(h.Store.Calls);
    }

    [Fact]
    public async Task CompletingPassesTheCommandAndTheMappedCompletion()
    {
        var h = new Harness();
        h.Store.CompleteResult = BackupMutationResult.NotFound;
        var identity = Identity();

        var result = await h.Service.CompleteAsync(identity, AttemptId,
            new RestoreTaskCompletionRequest { LeaseToken = LeaseToken, Status = "Failed", FailureCode = RestoreAgentFailureCodes.InsufficientDiskSpace, TargetState = "NotModified" }, default);

        Assert.Equal(BackupMutationResult.NotFound, result);
        var (command, completion) = Assert.Single(h.Store.Completions);
        Assert.Equal(new RestoreLeaseCommand(identity.TenantId, identity.AgentId, AttemptId, LeaseToken, Now.AddMinutes(7)), command);
        Assert.Equal(new RestoreCompletion(RestoreStatus.Failed, RestoreAgentFailureCodes.InsufficientDiskSpace, RestoreTargetState.NotModified, null), completion);
    }

    [Fact]
    public async Task ACancelledCompletionWithoutACodeReachesTheStoreWithTheCancelledCode()
    {
        var h = new Harness();
        await h.Service.CompleteAsync(Identity(), AttemptId, new RestoreTaskCompletionRequest { LeaseToken = LeaseToken, Status = "Cancelled", TargetState = "PartiallyRestored" }, default);

        var completion = Assert.Single(h.Store.Completions).Completion;
        Assert.Equal(RestoreStatus.Cancelled, completion.Status);
        Assert.Equal(RestoreFailureCodes.Cancelled, completion.FailureCode);
        Assert.Equal(RestoreTargetState.PartiallyRestored, completion.TargetState);
    }

    [Fact]
    public async Task ACompletionResultIsStoredAsTheReSerialisedTypedResult()
    {
        var h = new Harness();
        await h.Service.CompleteAsync(Identity(), AttemptId, SuccessRequest(SampleResult()), default);

        var completion = Assert.Single(h.Store.Completions).Completion;
        var stored = RestoreInputValidation.ReadResult(completion.ResultJson)!;
        Assert.Equal("ONLINE", stored.DatabaseState);
        Assert.Equal("Sales", Assert.Single(stored.FileMappings).LogicalName);
    }

    [Fact]
    public async Task AMalformedCompletionIsRefusedBeforeTheStoreIsAsked()
    {
        var h = new Harness();
        await Assert.ThrowsAsync<ArgumentException>(() => h.Service.CompleteAsync(Identity(), AttemptId, new RestoreTaskCompletionRequest { LeaseToken = LeaseToken, Status = "Succeeded", TargetState = "NotModified" }, default));
        await Assert.ThrowsAsync<ArgumentException>(() => h.Service.CompleteAsync(Identity(), AttemptId, new RestoreTaskCompletionRequest { LeaseToken = LeaseToken, Status = "Failed", FailureCode = "Cancelled", TargetState = "NotModified" }, default));
        await Assert.ThrowsAsync<ArgumentException>(() => h.Service.CompleteAsync(Identity(), AttemptId, new RestoreTaskCompletionRequest { LeaseToken = Guid.Empty, Status = "Succeeded", TargetState = "Online" }, default));
        await Assert.ThrowsAsync<ArgumentException>(() => h.Service.CompleteAsync(Identity(), AttemptId, SuccessRequest(new RestoreTaskResult { DatabaseState = "bad\0" }), default));
        Assert.Empty(h.Store.Calls);
    }


    private static IEnumerable<string> Declared(Type type) => type
        .GetFields(BindingFlags.Public | BindingFlags.Static)
        .Where(field => field.IsLiteral && field.FieldType == typeof(string))
        .Select(field => (string)field.GetRawConstantValue()!);

    private static List<string> AllFailureCodeConstants() =>
        Declared(typeof(RestoreFailureCodes)).Union(Declared(typeof(RestoreAgentFailureCodes))).ToList();

    [Fact]
    public void EveryDeclaredAgentCodeExceptCancelledIsReportable() => Assert.Equal(
        Declared(typeof(RestoreAgentFailureCodes)).Where(code => code != RestoreAgentFailureCodes.Cancelled).Order(StringComparer.Ordinal),
        RestoreAgentFailureCodes.Reportable.Order(StringComparer.Ordinal));

    public static TheoryData<string> FailureCodesExceptInternalError
    {
        get
        {
            var data = new TheoryData<string>();
            foreach (var code in AllFailureCodeConstants().Where(code => code != RestoreAgentFailureCodes.InternalError)) data.Add(code);
            return data;
        }
    }


    [Theory]
    [MemberData(nameof(FailureCodesExceptInternalError))]
    public void EveryFailureCodeHasItsOwnSpecificSentence(string code)
    {
        var reason = RestoreService.Reason(code);

        Assert.False(string.IsNullOrWhiteSpace(reason));
        Assert.NotEqual(GenericReason, reason);
        Assert.EndsWith(".", reason);
        Assert.DoesNotContain("internal error", reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void NoTwoFailureCodesShareASentence()
    {
        var specific = AllFailureCodeConstants().Where(code => code != RestoreAgentFailureCodes.InternalError).Select(code => RestoreService.Reason(code)).ToArray();
        Assert.Equal(specific.Length, specific.Distinct().Count());
    }

    [Fact]
    public void InternalErrorAndAnyUnknownCodeShareTheGenericInternalErrorSentence()
    {
        Assert.Equal(GenericReason, RestoreService.Reason(RestoreAgentFailureCodes.InternalError));
        Assert.Equal(GenericReason, RestoreService.Reason("SomethingTheBackendNeverHeardOf"));
        Assert.Equal(GenericReason, RestoreService.Reason(""));
        Assert.Equal(GenericReason, RestoreService.Reason("sqlrestorefailed"));
    }

    [Fact]
    public void NoCodeMeansNoReason() => Assert.Null(RestoreService.Reason(null));

    [Fact]
    public void HostKeyMismatchNamesTheHostKey()
    {
        Assert.Contains("host key", RestoreService.Reason("StorageHostKeyMismatch")!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void TheBackendOnlyOutcomesExplainThemselves()
    {
        Assert.Equal("The restore was cancelled.", RestoreService.Reason(RestoreFailureCodes.Cancelled));
        Assert.Contains("lease expired", RestoreService.Reason(RestoreFailureCodes.AgentLost));
        Assert.Contains("without touching the target", RestoreService.Reason(RestoreFailureCodes.NotClaimed));
    }

    [Fact]
    public void NoTargetStateMeansNoSummary() => Assert.Null(RestoreService.TargetStateSummary(null));

    [Fact]
    public void EveryTargetStateHasItsOwnSummary()
    {
        var summaries = Enum.GetValues<RestoreTargetState>().Select(state => RestoreService.TargetStateSummary(state)).ToArray();
        Assert.All(summaries, summary => Assert.False(string.IsNullOrWhiteSpace(summary)));
        Assert.Equal(4, summaries.Distinct().Count());
        Assert.Equal("The target server was not modified.", RestoreService.TargetStateSummary(RestoreTargetState.NotModified));
        Assert.Equal("The restored database is online.", RestoreService.TargetStateSummary(RestoreTargetState.Online));
        Assert.Contains("could not be established", RestoreService.TargetStateSummary(RestoreTargetState.Unknown));
    }

    [Fact]
    public void AnUndefinedTargetStateIsTreatedAsUnknownNeverAsHealthy() =>
        Assert.Equal(RestoreService.TargetStateSummary(RestoreTargetState.Unknown), RestoreService.TargetStateSummary((RestoreTargetState)99));


    private static (RestoreOperation Operation, BackupReplica Replica, RestoreClaim Claim) Claimed(bool agentLocal = false, RestoreOptions? options = null)
    {
        var agent = new AgentId(AgentGuid);
        var artifact = Artifact(Tenant);
        var replica = AddTo(artifact, agentLocal ? AgentReplica(artifact, AgentGuid, "tenant/2026/10/backup-local.bak") : CentralReplica(artifact, "tenant/2026/10/backup-central.bak"));
        var operation = Operation(access: agentLocal ? RestoreSourceAccess.AgentLocal : RestoreSourceAccess.CentralStorage, agent: agent, tenant: Tenant, replicaId: replica.Id,
            artifactId: artifact.Id, options: options, databaseName: "Sales_Restored");
        operation.QueueFirstAttempt(Guid.NewGuid(), Now);
        Claim(operation, Now.AddSeconds(10));
        return (operation, replica, new RestoreClaim(operation, operation.CurrentAttempt, replica));
    }

    [Theory]
    [InlineData(180, 180, 180, false)]
    [InlineData(-300, -300, -300, false)]
    [InlineData(330, 330, 330, false)]
    [InlineData(120, 60, 120, true)]
    [InlineData(60, 120, 120, true)]
    public void AStopTimeIsCarriedOnTheLargerOffsetOfTheLastTwoParts(int previousOffset, int lastOffset, int expectedOffset, bool clockChanged)
    {
        var (claim, target, logEndsAt) = ChainClaim(previousOffset, lastOffset);

        var snapshot = RestoreService.ToSnapshot(claim);

        Assert.Equal(target, snapshot.StopAt);
        Assert.Equal(TimeSpan.FromMinutes(expectedOffset), snapshot.StopAt!.Value.Offset);
        Assert.Equal(clockChanged ? logEndsAt : null, snapshot.EndOfLogAfterClockChange);
        Assert.Equal(clockChanged ? Math.Abs(previousOffset - lastOffset) : null, snapshot.ClockChangeMinutes);
    }

    [Theory]
    [InlineData(null, 60)]
    [InlineData(60, null)]
    public void AStopTimeIsNeverWrittenWithoutTheOffsetOfTheSource(int? previousOffset, int? lastOffset) =>
        Assert.Throws<InvalidOperationException>(() => RestoreService.ToSnapshot(ChainClaim(previousOffset, lastOffset).Claim));

    private static (RestoreClaim Claim, DateTimeOffset Target, DateTimeOffset LogEndsAt) ChainClaim(int? previousOffset, int? lastOffset)
    {
        var (seed, replica, _) = Claimed();
        var target = Now.AddMinutes(-10);
        var logEndsAt = Now.AddMinutes(-5);
        var operation = new RestoreOperation(Guid.NewGuid(), Tenant, Guid.NewGuid(), replica.Id, RestoreSourceAccess.CentralStorage, new AgentId(AgentGuid),
            seed.Target, "Sales_Restored", RestoreMode.NewDatabase, false, seed.Options, "chain-key", seed.RequestFingerprint, null, Now,
            requestedTargetTime: target, effectiveTargetTime: target);
        operation.QueueFirstAttempt(Guid.NewGuid(), Now);
        Claim(operation, Now.AddSeconds(10));
        RestorePartReplica Part(int ordinal, DateTimeOffset? ends, int? offset) =>
            new(ordinal, replica, RestoreSourceAccess.CentralStorage, BackupArtifact.PlainFormat, "", ends, offset);
        return (new RestoreClaim(operation, operation.CurrentAttempt!, replica, PartReplicas: [Part(1, null, previousOffset), Part(2, logEndsAt, lastOffset)]),
            target, logEndsAt);
    }

    [Fact]
    public void ACentralClaimIsProjectedFieldByField()
    {
        var (operation, replica, claim) = Claimed();
        var snapshot = RestoreService.ToSnapshot(claim);

        Assert.Equal(RestoreTaskProtocol.CurrentVersion, snapshot.Version);
        Assert.Equal(operation.Id, snapshot.OperationId);
        Assert.Equal(claim.Attempt.Id, snapshot.AttemptId);
        Assert.Equal(1, snapshot.AttemptNumber);
        Assert.Equal(Tenant.Value, snapshot.TenantId);
        Assert.Equal(claim.Attempt.LeaseToken, snapshot.LeaseToken);
        Assert.Equal(claim.Attempt.LeaseExpiresAt, snapshot.LeaseExpiresAt);
        Assert.Equal(Now.AddSeconds(10) + Lease, snapshot.LeaseExpiresAt);
        Assert.Equal(operation.ArtifactId, snapshot.Parts[0].ArtifactId);
        Assert.Equal(replica.Id, snapshot.Parts[0].ReplicaId);

        Assert.Equal("central", snapshot.Parts[0].Source.StorageProvider);
        Assert.Equal("default", snapshot.Parts[0].Source.StorageTarget);
        Assert.Equal("tenant/2026/10/backup-central.bak", snapshot.Parts[0].Source.StorageKey);
        Assert.Equal("Backend", snapshot.Parts[0].Source.StorageExecutionLocation);
        Assert.Equal(1000, snapshot.Parts[0].Source.SizeBytes);
        Assert.Equal(Hash, snapshot.Parts[0].Source.Checksum);
        Assert.Equal("sha256", snapshot.Parts[0].Source.ChecksumAlgorithm);
        Assert.Equal("CentralStorage", snapshot.Parts[0].Source.Access);

        Assert.Equal("sql01.corp.local", snapshot.Target.Host);
        Assert.Equal(1433, snapshot.Target.Port);
        Assert.False(snapshot.Target.IntegratedSecurity);
        Assert.Equal("sql-cred_1", snapshot.Target.DatabaseCredentialReference);
        Assert.True(snapshot.Target.Encrypt);
        Assert.False(snapshot.Target.TrustServerCertificate);

        Assert.Equal("Sales_Restored", snapshot.DatabaseName);
        Assert.Equal("NewDatabase", snapshot.Mode);
        Assert.Equal(new RestoreTaskOptions { TerminateActiveConnections = false, VerifyChecksum = true, VerifyBackup = true }, snapshot.Options);
        Assert.Equal("default", snapshot.StagingReference);
        Assert.Equal(RestoreService.StagingReference, snapshot.StagingReference);
        Assert.False(snapshot.CancellationRequested);
    }

    [Fact]
    public void AnAgentLocalClaimNamesTheAgentLocation()
    {
        var (_, replica, claim) = Claimed(agentLocal: true);
        var snapshot = RestoreService.ToSnapshot(claim);

        Assert.Equal("local", snapshot.Parts[0].Source.StorageProvider);
        Assert.Equal("Agent", snapshot.Parts[0].Source.StorageExecutionLocation);
        Assert.Equal("AgentLocal", snapshot.Parts[0].Source.Access);
        Assert.Equal(replica.Key, snapshot.Parts[0].Source.StorageKey);
    }

    [Fact]
    public void TheSnapshotCarriesTheRequestedOptionsAndMode()
    {
        var (_, _, claim) = Claimed(options: new RestoreOptions(TerminateActiveConnections: true, VerifyChecksum: false, VerifyBackup: false));
        var snapshot = RestoreService.ToSnapshot(claim);

        Assert.True(snapshot.Options.TerminateActiveConnections);
        Assert.False(snapshot.Options.VerifyChecksum);
        Assert.False(snapshot.Options.VerifyBackup);
    }

    [Fact]
    public void AReplaceRestoreIsProjectedAsTheReplaceMode()
    {
        var artifact = Artifact(Tenant);
        var replica = AddTo(artifact, CentralReplica(artifact));
        var operation = Operation(RestoreMode.ReplaceExistingDatabase, access: RestoreSourceAccess.CentralStorage, tenant: Tenant, replicaId: replica.Id, artifactId: artifact.Id);
        operation.QueueFirstAttempt(Guid.NewGuid(), Now);
        Claim(operation);

        Assert.Equal("ReplaceExistingDatabase", RestoreService.ToSnapshot(new RestoreClaim(operation, operation.CurrentAttempt, replica)).Mode);
    }
    [Fact]
    public void TheSnapshotCarriesTheBackupJobSourcePaths()
    {
        var (_, _, claim) = Claimed();
        var withPaths = claim with { SourcePaths = ["docs", "photos"] };

        Assert.Equal(["docs", "photos"], RestoreService.ToSnapshot(withPaths).Options.SourcePaths);
    }


    [Fact]
    public void ACancellationRequestIsVisibleInTheSnapshot()
    {
        var (operation, _, claim) = Claimed();
        operation.RequestCancellation(Now.AddSeconds(20));
        Assert.True(RestoreService.ToSnapshot(claim).CancellationRequested);
    }

    [Fact]
    public void TheSnapshotNeverCarriesTheIdempotencyKeyTheFingerprintTheRequesterOrASecret()
    {
        var (operation, replica, claim) = Claimed();
        var json = JsonSerializer.Serialize(RestoreService.ToSnapshot(claim));

        Assert.DoesNotContain(operation.IdempotencyKey, json);
        Assert.DoesNotContain(operation.RequestFingerprint, json);
        Assert.DoesNotContain(RequestedUserId.ToString(), json);
        Assert.DoesNotContain("password", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("secret", json, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(replica.Key, json);
        Assert.DoesNotContain("\\\\", json);
    }


    [Fact]
    public void APendingRestoreIsProjectedWithNoOutcomeYet()
    {
        var operation = Queued();
        var view = RestoreService.ToView(operation, includeResult: true);

        Assert.Equal(operation.Id, view.Id);
        Assert.Equal(operation.ArtifactId, view.ArtifactId);
        Assert.Equal(operation.ReplicaId, view.ReplicaId);
        Assert.Equal(operation.AgentId.Value, view.AgentId);
        Assert.Equal(RestoreStatus.Pending, view.Status);
        Assert.Equal(RestoreMode.NewDatabase, view.Mode);
        Assert.Equal(RestoreOverwritePolicy.Forbidden, view.OverwritePolicy);
        Assert.Equal(RestoreSourceAccess.CentralStorage, view.SourceAccess);
        Assert.Equal("Sales", view.DatabaseName);
        Assert.Equal(new RestoreTargetView("sql01.corp.local", 1433, false, "sql-cred_1", true, false), view.Target);
        Assert.Equal(new RestoreOptionsView(false, true, true), view.Options);
        Assert.Equal(Now, view.CreatedAt);
        Assert.Null(view.StartedAt);
        Assert.Null(view.CompletedAt);
        Assert.Null(view.CancellationRequestedAt);
        Assert.Null(view.FailureCode);
        Assert.Null(view.Reason);
        Assert.Null(view.TargetState);
        Assert.Null(view.TargetStateSummary);
        Assert.Equal(new RestoreProgressView(null, null, null), view.Progress);
        Assert.True(view.ReplicaPinned);
        Assert.Null(view.Result);

        var attempt = Assert.Single(view.Attempts);
        Assert.Equal(operation.CurrentAttempt.Id, attempt.Id);
        Assert.Equal(1, attempt.Number);
        Assert.Equal(RestoreStatus.Pending, attempt.Status);
        Assert.Equal(Now, attempt.CreatedAt);
        Assert.Null(attempt.LeasedAt);
        Assert.Null(attempt.StartedAt);
        Assert.Null(attempt.CompletedAt);
        Assert.Null(attempt.FailureCode);
        Assert.Null(attempt.Reason);
        Assert.Null(attempt.TargetState);
        Assert.Null(attempt.ProgressStage);
    }

    [Fact]
    public void ARunningRestoreShowsItsLatestProgressAndStaysPinned()
    {
        var operation = Running(out var token);
        operation.Progress(token, Now.AddSeconds(30), RestoreStages.Restoring, 42.5);

        var view = RestoreService.ToView(operation, includeResult: true);

        Assert.Equal(RestoreStatus.Running, view.Status);
        Assert.Equal(Now, view.StartedAt);
        Assert.Null(view.CompletedAt);
        Assert.Equal(new RestoreProgressView(RestoreStages.Restoring, 42.5, Now.AddSeconds(30)), view.Progress);
        Assert.True(view.ReplicaPinned);
        Assert.Null(view.TargetState);
        Assert.Null(view.TargetStateSummary);
        var attempt = Assert.Single(view.Attempts);
        Assert.Equal(RestoreStatus.Running, attempt.Status);
        Assert.Equal(Now, attempt.LeasedAt);
        Assert.Equal(Now, attempt.StartedAt);
        Assert.Equal(RestoreStages.Restoring, attempt.ProgressStage);
        Assert.Equal(42.5, attempt.ProgressPercent);
        Assert.Equal(Now.AddSeconds(30), attempt.ProgressAt);
    }

    [Fact]
    public void ASucceededRestoreShowsTheOnlineTargetAndReleasesThePinInTheView()
    {
        var operation = SucceededWithResult();
        var view = RestoreService.ToView(operation, includeResult: true);

        Assert.Equal(RestoreStatus.Succeeded, view.Status);
        Assert.Equal(RestoreTargetState.Online, view.TargetState);
        Assert.Equal("The restored database is online.", view.TargetStateSummary);
        Assert.Null(view.FailureCode);
        Assert.Null(view.Reason);
        Assert.Equal(Now.AddMinutes(1), view.CompletedAt);
        Assert.False(view.ReplicaPinned);
        Assert.Equal(new RestoreProgressView(RestoreStages.Completed, 100, Now.AddMinutes(1)), view.Progress);
        Assert.Equal(RestoreStatus.Succeeded, Assert.Single(view.Attempts).Status);
        Assert.Equal(RestoreTargetState.Online, Assert.Single(view.Attempts).TargetState);
    }

    [Fact]
    public void TheResultIsOnlyIncludedWhenAsked()
    {
        var operation = SucceededWithResult();

        var detailed = RestoreService.ToView(operation, includeResult: true);
        Assert.NotNull(detailed.Result);
        Assert.True(detailed.Result.ChecksumVerified);
        Assert.True(detailed.Result.BackupVerified);
        Assert.Equal("ONLINE", detailed.Result.DatabaseState);
        Assert.Equal("A warning.", Assert.Single(detailed.Result.Warnings).Message);
        Assert.Equal("/data/Sales_Restored.mdf", Assert.Single(detailed.Result.FileMappings).TargetPhysicalName);

        Assert.Null(RestoreService.ToView(operation, includeResult: false).Result);
    }

    [Fact]
    public void AnUnreadableStoredResultIsShownAsNoResult()
    {
        var operation = Terminal(new RestoreCompletion(RestoreStatus.Succeeded, null, RestoreTargetState.Online, "this is not json"));
        Assert.Null(RestoreService.ToView(operation, includeResult: true).Result);
    }

    [Fact]
    public void AFailedRestoreShowsItsCodeASentenceAndWhatWasLeftOnTheTarget()
    {
        var operation = Terminal(new RestoreCompletion(RestoreStatus.Failed, RestoreAgentFailureCodes.SqlRestoreFailed, RestoreTargetState.PartiallyRestored, null));
        var view = RestoreService.ToView(operation, includeResult: true);

        Assert.Equal(RestoreStatus.Failed, view.Status);
        Assert.Equal("SqlRestoreFailed", view.FailureCode);
        Assert.Equal(RestoreService.Reason(RestoreAgentFailureCodes.SqlRestoreFailed), view.Reason);
        Assert.Equal(RestoreTargetState.PartiallyRestored, view.TargetState);
        Assert.Equal(RestoreService.TargetStateSummary(RestoreTargetState.PartiallyRestored), view.TargetStateSummary);
        Assert.False(view.ReplicaPinned);
        var attempt = Assert.Single(view.Attempts);
        Assert.Equal("SqlRestoreFailed", attempt.FailureCode);
        Assert.Equal(view.Reason, attempt.Reason);
        Assert.Equal(RestoreTargetState.PartiallyRestored, attempt.TargetState);
        Assert.Equal(RestoreStages.Failed, view.Progress.Stage);
    }

    [Fact]
    public void ACancelledPendingRestoreShowsTheCancellationAndAnUntouchedTarget()
    {
        var operation = Queued();
        operation.RequestCancellation(Now.AddSeconds(30));
        var view = RestoreService.ToView(operation, includeResult: true);

        Assert.Equal(RestoreStatus.Cancelled, view.Status);
        Assert.Equal("Cancelled", view.FailureCode);
        Assert.Equal("The restore was cancelled.", view.Reason);
        Assert.Equal(RestoreTargetState.NotModified, view.TargetState);
        Assert.Equal("The target server was not modified.", view.TargetStateSummary);
        Assert.Equal(Now.AddSeconds(30), view.CancellationRequestedAt);
        Assert.Equal(Now.AddSeconds(30), view.CompletedAt);
        Assert.False(view.ReplicaPinned);
        Assert.Null(view.Result);
        Assert.Equal(RestoreStages.Cancelled, view.Progress.Stage);
        Assert.Equal(RestoreStatus.Cancelled, Assert.Single(view.Attempts).Status);
    }

    [Fact]
    public void ACancellationRequestOnARunningRestoreIsVisibleWhileItIsStillActive()
    {
        var operation = Running(out _);
        operation.RequestCancellation(Now.AddSeconds(30));
        var view = RestoreService.ToView(operation, includeResult: false);

        Assert.Equal(RestoreStatus.Running, view.Status);
        Assert.Equal(Now.AddSeconds(30), view.CancellationRequestedAt);
        Assert.True(view.ReplicaPinned);
        Assert.Null(view.CompletedAt);
        Assert.Null(view.FailureCode);
    }

    [Fact]
    public void AnAgentLostRestoreShowsAnUnknownTargetAndTheLeaseSentence()
    {
        var operation = Running(out _);
        operation.Expire(Now + Lease);
        var view = RestoreService.ToView(operation, includeResult: true);

        Assert.Equal(RestoreStatus.AgentLost, view.Status);
        Assert.Equal("AgentLost", view.FailureCode);
        Assert.Equal(RestoreService.Reason(RestoreFailureCodes.AgentLost), view.Reason);
        Assert.Equal(RestoreTargetState.Unknown, view.TargetState);
        Assert.Equal(RestoreService.TargetStateSummary(RestoreTargetState.Unknown), view.TargetStateSummary);
        Assert.False(view.ReplicaPinned);
        var attempt = Assert.Single(view.Attempts);
        Assert.Equal(RestoreStatus.AgentLost, attempt.Status);
        Assert.Equal("AgentLost", attempt.FailureCode);
        Assert.Equal(view.Reason, attempt.Reason);
        Assert.Equal(RestoreTargetState.Unknown, attempt.TargetState);
    }

    [Fact]
    public void AnUnclaimedRestoreShowsTheNotClaimedSentence()
    {
        var operation = Queued();
        operation.ExpireUnclaimed(Now + TimeSpan.FromHours(1), TimeSpan.FromHours(1));
        var view = RestoreService.ToView(operation, includeResult: false);

        Assert.Equal(RestoreStatus.Cancelled, view.Status);
        Assert.Equal("NotClaimed", view.FailureCode);
        Assert.Equal(RestoreService.Reason(RestoreFailureCodes.NotClaimed), view.Reason);
        Assert.Equal(RestoreTargetState.NotModified, view.TargetState);
        Assert.Null(view.CancellationRequestedAt);
    }

    [Fact]
    public void AReplaceRestoreIsProjectedWithItsOverwritePolicy()
    {
        var operation = Queued(RestoreMode.ReplaceExistingDatabase);
        var view = RestoreService.ToView(operation, includeResult: false);

        Assert.Equal(RestoreMode.ReplaceExistingDatabase, view.Mode);
        Assert.Equal(RestoreOverwritePolicy.ReplaceExisting, view.OverwritePolicy);
    }

    [Fact]
    public void AnAgentLocalRestoreIsProjectedWithItsSourceAccessAndCustomOptions()
    {
        var operation = Queued(access: RestoreSourceAccess.AgentLocal, options: new RestoreOptions(true, false, false));
        var view = RestoreService.ToView(operation, includeResult: false);

        Assert.Equal(RestoreSourceAccess.AgentLocal, view.SourceAccess);
        Assert.Equal(new RestoreOptionsView(true, false, false), view.Options);
    }

    [Fact]
    public void TheViewNeverCarriesTheIdempotencyKeyOrTheFingerprint()
    {
        var operation = SucceededWithResult();
        var json = JsonSerializer.Serialize(RestoreService.ToView(operation, includeResult: true));

        Assert.DoesNotContain(operation.IdempotencyKey, json);
        Assert.DoesNotContain(operation.RequestFingerprint, json);
        Assert.DoesNotContain(RequestedUserId.ToString(), json);
    }
    [Fact]
    public async Task AChainStartCreatesAJobLevelRestoreWithItsPrecheckAndNoArtifact()
    {
        var h = new Harness();
        var operation = Queued();
        h.Store.OnCreateChain = _ => new RestoreChainCreateResult(RestoreChainCreateOutcome.Created, operation);

        var result = await h.Service.StartChainAsync(Tenant, JobGuid, "key-1", User, ChainRequest(), default);

        Assert.Equal(RestoreStartOutcome.Started, result.Outcome);
        Assert.Equal(operation.Id, result.Restore!.Id);
        var command = Assert.Single(h.Store.CreatedChains);
        Assert.Equal(Tenant, command.TenantId);
        Assert.Equal(JobGuid, command.JobId);
        Assert.Equal(PrecheckGuid, command.PrecheckId);
        Assert.Equal(new AgentId(AgentGuid), command.AgentId);
        Assert.Equal("key-1", command.IdempotencyKey);
        Assert.Equal(User, command.RequestedByUserId);
        Assert.Equal(64, command.RequestFingerprint.Length);
        Assert.Empty(h.Store.Created);
    }

    [Fact]
    public async Task AChangedChainPlanReturnsTheFreshPrecheckInsteadOfStarting()
    {
        var h = new Harness();
        var fresh = new RestorePlanPrecheckView(Guid.NewGuid(), RestorePlanCheckOutcome.Changed, RestorePlanReasons.NewerLog, Guid.NewGuid(), Guid.NewGuid(), "Sales",
            Now, Now.AddMinutes(1), [], null, null, RequiresConfirmation: true);
        h.Store.OnCreateChain = _ => new RestoreChainCreateResult(RestoreChainCreateOutcome.PlanChanged, FreshPrecheck: fresh);

        var result = await h.Service.StartChainAsync(Tenant, JobGuid, "key-1", User, ChainRequest(), default);

        Assert.Equal(RestoreStartOutcome.PrecheckRejected, result.Outcome);
        Assert.Equal("plan_changed", result.Code);
        Assert.Same(fresh, result.Precheck);
        Assert.Null(result.Restore);
    }

    [Fact]
    public async Task AChainReplaceRequiresTheExactOverwriteConfirmation()
    {
        var h = new Harness();

        var missing = await Assert.ThrowsAsync<InvalidRestoreRequestException>(() =>
            h.Service.StartChainAsync(Tenant, JobGuid, "key-1", User, ChainRequest("ReplaceExistingDatabase"), default));
        var mismatch = await Assert.ThrowsAsync<InvalidRestoreRequestException>(() =>
            h.Service.StartChainAsync(Tenant, JobGuid, "key-1", User, ChainRequest("ReplaceExistingDatabase", "Other"), default));

        Assert.Equal("confirmOverwrite", missing.Field);
        Assert.Equal("confirmation_required", missing.Code);
        Assert.Equal("confirmOverwrite", mismatch.Field);
        Assert.Equal("confirmation_mismatch", mismatch.Code);
        Assert.Empty(h.Store.CreatedChains);
    }
    [Fact]
    public void ADifferentialArtifactIsRejectedWithAPointerToTheChainRestoreWhileAFullStillRestores()
    {
        var differential = Artifact(backupType: BackupTypes.Differential);
        var differentialReplica = AddTo(differential, CentralReplica(differential));
        var full = Artifact();
        var fullReplica = AddTo(full, CentralReplica(full));

        var rejected = RestoreSourceEvaluator.Evaluate(differential, differentialReplica, AgentId.New(), Now);
        var admitted = RestoreSourceEvaluator.Evaluate(full, fullReplica, AgentId.New(), Now);

        Assert.Equal(RestoreSourceRejection.BackupTypeUnsupported, rejected.Rejection);
        Assert.Contains("chain restore", RestoreService.RejectionMessage(rejected.Rejection!.Value), StringComparison.OrdinalIgnoreCase);
        Assert.True(admitted.Eligible);
    }
}
