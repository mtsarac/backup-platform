using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BackupPlatform.Contracts.Backups;
using BackupPlatform.Contracts.Restores;
using BackupPlatform.Domain.Restores;

namespace BackupPlatform.Application.Restores;

public sealed record ValidatedRestoreRequest(RestoreTarget Target, string DatabaseName, RestoreMode Mode, bool OverwriteConfirmed, RestoreOptions Options, string Fingerprint);

public sealed record ValidatedChainRestoreRequest(Guid JobId, Guid PrecheckId, Guid AgentId, RestoreTarget Target, string DatabaseName, RestoreMode Mode,
    bool OverwriteConfirmed, RestoreOptions Options, string Fingerprint);

public static class RestoreInputValidation
{
    public const int MaxPreCheckItems = 64;
    public const int MaxWarnings = 64;
    public const int MaxFileMappings = 256;
    public const int MaxVerificationChecks = 16;
    public const int MaxRestoreParts = 512;
    private static readonly string[] PreCheckStatuses = ["Passed", "Warning", "Failed", "Skipped"];
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static ValidatedRestoreRequest Validate(Guid artifactId, StartRestoreRequest request, RestorePurpose purpose = RestorePurpose.Execution)
    {
        ArgumentNullException.ThrowIfNull(request);
        Check(request.AgentId != Guid.Empty, "agentId");
        Check(request.ReplicaId != Guid.Empty, "replicaId");
        Check(request.PrecheckId != Guid.Empty, "precheckId");
        Check(purpose == RestorePurpose.Execution || request.PrecheckId is null, "precheckId");
        var target = ParseTarget(request.Target);
        if (purpose is RestorePurpose.Discovery or RestorePurpose.Verification) Check(request.DatabaseName == string.Empty, "databaseName");
        else ValidateDatabaseNameSyntax(request.DatabaseName);
        var mode = ParseModeAndConfirmation(request.Mode, request.DatabaseName, request.ConfirmOverwrite, purpose);
        var verification = purpose == RestorePurpose.Verification;
        var options = ParseOptions(request.Options, verification);
        var confirmed = purpose == RestorePurpose.Execution && mode == RestoreMode.ReplaceExistingDatabase;
        var fingerprint = Fingerprint(artifactId, request.AgentId, request.ReplicaId, target, request.DatabaseName, mode, options);
        if (request.PrecheckId is { } precheckId)
            fingerprint = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(fingerprint + ":" + precheckId.ToString("D"))));
        return new ValidatedRestoreRequest(target, request.DatabaseName, mode, confirmed, options, fingerprint);
    }

    public static ValidatedChainRestoreRequest ValidateChain(Guid jobId, StartChainRestoreRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        Check(jobId != Guid.Empty, "jobId");
        Check(request.PrecheckId != Guid.Empty, "precheckId");
        Check(request.AgentId != Guid.Empty, "agentId");
        var target = ParseTarget(request.Target);
        ValidateDatabaseNameSyntax(request.DatabaseName);
        var mode = ParseModeAndConfirmation(request.Mode, request.DatabaseName, request.ConfirmOverwrite, RestorePurpose.Execution);
        var options = ParseOptions(request.Options, verification: false);
        var canonical = JsonSerializer.Serialize(new CanonicalChainRequest(jobId, request.PrecheckId, request.AgentId, target.Host, target.Port, target.IntegratedSecurity,
            target.DatabaseCredentialReference, target.Encrypt, target.TrustServerCertificate, request.DatabaseName, mode.ToString(), options.TerminateActiveConnections,
            options.VerifyChecksum, options.VerifyBackup, options.Files));
        var fingerprint = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("restore-chain-request-v1:" + canonical)));
        return new ValidatedChainRestoreRequest(jobId, request.PrecheckId, request.AgentId, target, request.DatabaseName, mode,
            mode == RestoreMode.ReplaceExistingDatabase, options, fingerprint);
    }

    private static RestoreTarget ParseTarget(RestoreTargetRequest? target)
    {
        Check(target is not null, "target");
        Check(Text(target!.Host, 253) && target.Host.All(character => char.IsAsciiLetterOrDigit(character) || character is '.' or '-' or '_' or '\\' or ':'), "target.host");
        Check(target.Port is null or >= 1 and <= 65535, "target.port");
        Check(target.IntegratedSecurity
            ? target.DatabaseCredentialReference is null
            : Text(target.DatabaseCredentialReference, 64) && target.DatabaseCredentialReference!.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_'),
            "target.databaseCredentialReference");
        var domainTarget = new RestoreTarget(target.Host, target.Port, target.IntegratedSecurity, target.DatabaseCredentialReference, target.Encrypt, target.TrustServerCertificate);
        try { domainTarget.Validate(); }
        catch (ArgumentException) { throw new InvalidRestoreRequestException("target"); }
        return domainTarget;
    }

    private static void ValidateDatabaseNameSyntax(string databaseName)
    {
        try { RestoreOperation.ValidateDatabaseNameSyntax(databaseName); }
        catch (ArgumentException) { throw new InvalidRestoreRequestException("databaseName"); }
    }

    private static RestoreMode ParseModeAndConfirmation(string? modeValue, string databaseName, string? confirmOverwrite, RestorePurpose purpose)
    {
        var mode = ParseMode(modeValue);
        Check(purpose != RestorePurpose.Verification || mode == RestoreMode.NewDatabase, "mode");
        if (purpose == RestorePurpose.Execution && mode == RestoreMode.ReplaceExistingDatabase)
        {
            if (confirmOverwrite is null) throw new InvalidRestoreRequestException("confirmOverwrite", "confirmation_required");
            if (!string.Equals(confirmOverwrite, databaseName, StringComparison.Ordinal)) throw new InvalidRestoreRequestException("confirmOverwrite", "confirmation_mismatch");
        }
        else if (confirmOverwrite is not null) throw new InvalidRestoreRequestException("confirmOverwrite", "not_applicable");
        return mode;
    }

    private static RestoreOptions ParseOptions(RestoreOptionsRequest? request, bool verification)
    {
        var options = new RestoreOptions(!verification && (request?.TerminateActiveConnections ?? false), request?.VerifyChecksum ?? true, request?.VerifyBackup ?? true)
        {
            Files = request?.Files is { } files ? new FileRestorePolicy { Paths = files.Paths, RelativeDirectory = files.RelativeDirectory } : null
        };
        try { options.Files?.Validate(); }
        catch (ArgumentException) { throw new InvalidRestoreRequestException("options.files"); }
        return options;
    }

    private static string Fingerprint(Guid artifactId, Guid agentId, Guid? replicaId, RestoreTarget target, string databaseName, RestoreMode mode, RestoreOptions options)
    {
        var canonical = JsonSerializer.Serialize(new CanonicalRequest(artifactId, agentId, replicaId, target.Host, target.Port, target.IntegratedSecurity, target.DatabaseCredentialReference,
            target.Encrypt, target.TrustServerCertificate, databaseName, mode.ToString(), options.TerminateActiveConnections, options.VerifyChecksum, options.VerifyBackup, options.Files));
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("restore-request-v1:" + canonical)));
    }

    private sealed record CanonicalRequest(Guid ArtifactId, Guid AgentId, Guid? ReplicaId, string Host, int? Port, bool IntegratedSecurity, string? CredentialReference,
        bool Encrypt, bool TrustServerCertificate, string DatabaseName, string Mode, bool TerminateActiveConnections, bool VerifyChecksum, bool VerifyBackup,
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] FileRestorePolicy? Files);

    private sealed record CanonicalChainRequest(Guid JobId, Guid PrecheckId, Guid AgentId, string Host, int? Port, bool IntegratedSecurity, string? CredentialReference,
        bool Encrypt, bool TrustServerCertificate, string DatabaseName, string Mode, bool TerminateActiveConnections, bool VerifyChecksum, bool VerifyBackup,
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] FileRestorePolicy? Files);

    private static RestoreMode ParseMode(string? value)
    {
        if (string.IsNullOrEmpty(value)) return RestoreMode.NewDatabase;
        foreach (var name in Enum.GetNames<RestoreMode>())
            if (string.Equals(name, value, StringComparison.OrdinalIgnoreCase)) return Enum.Parse<RestoreMode>(name);
        throw new InvalidRestoreRequestException("mode");
    }


    public static bool IsValidProgress(BackupTaskProgressRequest request) => request.LeaseToken != Guid.Empty && RestoreStages.IsKnown(request.Stage) &&
        request.Stage is not (RestoreStages.Completed or RestoreStages.Failed or RestoreStages.Cancelled) &&
        (request.Percent is null || double.IsFinite(request.Percent.Value) && request.Percent is >= 0 and <= 100);

    public static bool IsValidStart(BackupTaskStartRequest request) => request.LeaseToken != Guid.Empty &&
        Bounded(request.SoftwareVersion, 64) && Bounded(request.ProtocolVersion, 32) && Bounded(request.Platform, 32);

    public static RestoreCompletion ToCompletion(RestoreTaskCompletionRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.LeaseToken == Guid.Empty) throw new ArgumentException("A lease token is required.");
        var status = request.Status switch
        {
            "Succeeded" => RestoreStatus.Succeeded,
            "Failed" => RestoreStatus.Failed,
            "Cancelled" => RestoreStatus.Cancelled,
            _ => throw new ArgumentException("Invalid terminal outcome.")
        };
        var targetState = ParseTargetState(request.TargetState);
        var failureCode = request.FailureCode;
        switch (status)
        {
            case RestoreStatus.Succeeded:
                var isPreparation = request.Result?.Discovery is not null || request.Result?.Verification is not null || request.Result?.PreCheck is { Count: > 0 };
                var validState = isPreparation
                    ? targetState is RestoreTargetState.Online or RestoreTargetState.NotModified
                    : targetState == RestoreTargetState.Online;
                if (failureCode is not null || !validState)
                    throw new ArgumentException("Success requires an online target and no failure code.");
                break;
            case RestoreStatus.Failed:
                if (failureCode is null || !RestoreAgentFailureCodes.Reportable.Contains(failureCode)) throw new ArgumentException("Invalid failure category.");
                if (targetState == RestoreTargetState.Online) throw new ArgumentException("A failed restore cannot leave an online restored database.");
                break;
            default:
                if (failureCode is not (null or RestoreFailureCodes.Cancelled)) throw new ArgumentException("Invalid cancellation category.");
                if (targetState == RestoreTargetState.Online) throw new ArgumentException("A cancelled restore cannot leave an online restored database.");
                failureCode = RestoreFailureCodes.Cancelled;
                break;
        }
        var reports = request.Result?.Parts is { Count: > 0 } reported
            ? reported.Select(part => new RestorePartReport(part.Ordinal, ParsePartOutcome(part.Outcome))).ToArray()
            : [];
        if (reports.Select(report => report.Ordinal).Distinct().Count() != reports.Length) throw new ArgumentException("A restore result repeats a part.");
        if (status == RestoreStatus.Succeeded && reports.Any(report => report.Outcome != RestorePartOutcome.Applied))
            throw new ArgumentException("A successful restore cannot report an unapplied part.");
        string? resultJson = null;
        if (request.Result is { } result)
        {
            ValidateResult(result);
            resultJson = JsonSerializer.Serialize(DedupePreCheck(result), JsonOptions);
            if (resultJson.Length > RestoreOperation.MaxResultJsonLength) throw new ArgumentException("The restore result is too large.");
        }
        return new RestoreCompletion(status, failureCode, targetState, resultJson,
            RestoreVerificationCleanupOutcomes.IsRemoved(request.Result?.Verification?.Cleanup), status == RestoreStatus.Succeeded ? request.Result?.RetainedDatabaseName : null)
        { PartReports = reports };
    }

    private static RestorePartOutcome ParsePartOutcome(string? value) => value switch
    {
        RestoreTaskPartOutcomes.Applied => RestorePartOutcome.Applied,
        RestoreTaskPartOutcomes.Failed => RestorePartOutcome.Failed,
        RestoreTaskPartOutcomes.Cancelled or RestoreTaskPartOutcomes.NotApplied => RestorePartOutcome.Cancelled,
        _ => throw new ArgumentException("Invalid restore part outcome.")
    };

    public static RestoreTaskResult? ReadResult(string? json)
    {
        if (json is null) return null;
        try { return JsonSerializer.Deserialize<RestoreTaskResult>(json, JsonOptions) is { } result ? DedupePreCheck(result) : null; }
        catch (JsonException) { return null; }
    }

    private static RestoreTaskResult DedupePreCheck(RestoreTaskResult result)
    {
        if (result.PreCheck is null || result.PreCheck.Select(item => item.CheckId).Distinct(StringComparer.Ordinal).Count() == result.PreCheck.Count) return result;
        var worst = new Dictionary<string, RestorePreCheckItemResult>(StringComparer.Ordinal);
        foreach (var item in result.PreCheck)
            if (!worst.TryGetValue(item.CheckId, out var kept) || Severity(item.Status) > Severity(kept.Status)) worst[item.CheckId] = item;
        return result with { PreCheck = [.. result.PreCheck.Select(item => item.CheckId).Distinct(StringComparer.Ordinal).Select(id => worst[id])] };
    }

    private static int Severity(string status) => status switch { "Failed" => 3, "Warning" => 2, "Passed" => 1, _ => 0 };

    private static RestoreTargetState ParseTargetState(string? value)
    {
        foreach (var name in Enum.GetNames<RestoreTargetState>())
            if (string.Equals(name, value, StringComparison.Ordinal)) return Enum.Parse<RestoreTargetState>(name);
        throw new ArgumentException("Invalid target state.");
    }

    private static void ValidateResult(RestoreTaskResult result)
    {
        if (result.PreCheck is not { Count: <= MaxPreCheckItems } preCheck || result.Warnings is not { Count: <= MaxWarnings } warnings ||
            result.FileMappings is not { Count: <= MaxFileMappings } mappings) throw new ArgumentException("A restore result list is missing or too long.");
        foreach (var item in preCheck)
        {
            Require(item is not null && Safe(item.CheckId, 64, required: true) && PreCheckStatuses.Contains(item.Status, StringComparer.Ordinal) &&
                Safe(item.ReasonCode, 64, required: true) && item.ReasonCode.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_' or '.') && Safe(item.Message, 512));
        }
        foreach (var warning in warnings) Require(warning is not null && Safe(warning.Code, 64, required: true) && Safe(warning.Message, 512));
        foreach (var mapping in mappings)
        {
            Require(mapping is not null && Safe(mapping.LogicalName, 128, required: true) && Safe(mapping.FileType, 16) && Safe(mapping.FileGroupName, 128) &&
                Safe(mapping.SourcePhysicalName, 1024) && mapping.TargetPhysicalName is not "" && Safe(mapping.TargetPhysicalName, 1024) && mapping.SizeBytes >= 0);
        }
        if (result.SourceBackup is { } source)
        {
            Require(Safe(source.DatabaseName, 128) && Safe(source.BackupType, 32) && Safe(source.SourceServerName, 256) && Safe(source.SourceServerVersion, 64) &&
                Safe(source.Collation, 128) && source.Position >= 0 && source.BackupSizeBytes >= 0 && source.CompatibilityLevel is null or >= 0 and <= 1000);
        }
        if (result.TargetServer is { } server)
            Require(Safe(server.ServerName, 256) && Safe(server.InstanceName, 256) && Safe(server.Version, 64) && Safe(server.Edition, 128) && Safe(server.HostPlatform, 64));
        if (result.RetainedDatabaseName is not null) Require(PlatformDatabaseNames.IsRollback(result.RetainedDatabaseName));
        if (result.Verification is { } verification)
        {
            Require(verification.Checks is { Count: <= MaxVerificationChecks } && verification.UserTableCount is null or >= 0 && verification.ReadableTableCount is null or >= 0 &&
                (verification.Cleanup is RestoreVerificationCleanupOutcomes.Dropped or RestoreVerificationCleanupOutcomes.NotCreated or RestoreVerificationCleanupOutcomes.Failed) &&
                (verification.CleanupReasonCode is null || Safe(verification.CleanupReasonCode, 64, required: true) &&
                    verification.CleanupReasonCode.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_' or '.')));
            foreach (var check in verification.Checks)
                Require(check is not null && Safe(check.CheckId, 64, required: true) && check.Status is "Passed" or "Failed" && Safe(check.ReasonCode, 64, required: true) &&
                    check.ReasonCode.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_' or '.') && Safe(check.Message, 512));
        }
        Require(Safe(result.DatabaseState, 64) && Safe(result.TargetStateNote, 512));
        if (result.Parts is { Count: > 0 } parts)
        {
            Require(parts.Count <= MaxRestoreParts);
            foreach (var part in parts)
                Require(part is not null && part.Ordinal >= 1 && Safe(part.BackupType, 32, required: true) && Safe(part.Outcome, 16, required: true) && Safe(part.FailureCode, 64));
        }
    }

    private static void Require(bool valid)
    {
        if (!valid) throw new ArgumentException("Invalid restore result.");
    }

    private static bool Safe(string? value, int maximum, bool required = false)
    {
        if (value is null) return !required;
        if (value.Length > maximum || required && value.Length == 0) return false;
        for (var index = 0; index < value.Length; index++)
        {
            var character = value[index];
            if (char.IsControl(character)) return false;
            if (char.IsHighSurrogate(character) && index + 1 < value.Length && char.IsLowSurrogate(value[index + 1])) { index++; continue; }
            if (char.IsSurrogate(character)) return false;
        }
        return true;
    }

    public static bool IsSafeCode(string? code) => code is { Length: > 0 and <= 64 } && code.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_' or '.');

    private static bool Bounded(string? value, int maximum) => value is { Length: > 0 } && value.Length <= maximum && !value.Any(char.IsControl);

    private static bool Text(string? value, int maximum) => !string.IsNullOrWhiteSpace(value) && value.Length <= maximum && !value.Any(char.IsControl);

    private static void Check(bool valid, string field)
    {
        if (!valid) throw new InvalidRestoreRequestException(field);
    }
}
