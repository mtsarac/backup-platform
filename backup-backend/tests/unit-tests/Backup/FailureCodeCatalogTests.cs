using System.Reflection;
using BackupPlatform.Application.Backups;
using BackupPlatform.Domain.Backups;

namespace BackupPlatform.UnitTests.Backup;

public sealed class FailureCodeCatalogTests
{
    private static IEnumerable<string> Declared(Type type) => type.GetFields(BindingFlags.Public | BindingFlags.Static)
        .Where(field => field.IsLiteral).Select(field => (string)field.GetRawConstantValue()!);

    public static TheoryData<string> AdmissionCodes => [.. Declared(typeof(BackupAdmissionDenialCodes))];

    [Theory]
    [MemberData(nameof(AdmissionCodes))]
    public void EveryAdmissionDenialIsKnownToTheAudit(string code) => Assert.True(BackupAdmissionDenialCodes.IsKnown(code));

    [Theory]
    [MemberData(nameof(AdmissionCodes))]
    public void EveryAdmissionDenialNamesItsOwnCause(string code)
    {
        if (code == BackupAdmissionDenialCodes.QuotaExceeded) return;

        Assert.NotEqual(BackupOrchestrator.AdmissionMessage(BackupAdmissionDenialCodes.QuotaExceeded), BackupOrchestrator.AdmissionMessage(code));
        Assert.NotEqual(BackupOrchestrator.AdmissionMessage("not-a-code"), BackupOrchestrator.AdmissionMessage(code));
    }

    [Fact]
    public void AnUnknownDenialDoesNotGuessACause() =>
        Assert.StartsWith("No run was started for an unexpected reason", BackupOrchestrator.AdmissionMessage("not-a-code"));

    public static TheoryData<string> TerminalReasons => [.. Declared(typeof(BackupFailureCodes))];

    [Theory]
    [MemberData(nameof(TerminalReasons))]
    public void EveryTerminalReasonARunCanCarryIsKnownToTheAudit(string code) => Assert.True(BackupFailureCodes.IsKnown(code));

    [Theory]
    [MemberData(nameof(TerminalReasons))]
    public void EveryTerminalReasonNamesItsOwnCause(string code)
    {
        if (code == BackupFailureCodes.InternalError) return;

        Assert.NotEqual(BackupOrchestrator.Reason("not-a-code"), BackupOrchestrator.Reason(code));
    }

    [Fact]
    public void NoTwoTerminalReasonsShareASentence()
    {
        var sentences = Declared(typeof(BackupFailureCodes)).Select(BackupOrchestrator.Reason).ToArray();

        Assert.Equal(sentences.Length, sentences.Distinct().Count());
    }
}
