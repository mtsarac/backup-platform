using System.Reflection;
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

    public static TheoryData<string> TerminalReasons => [.. Declared(typeof(BackupFailureCodes))];

    [Theory]
    [MemberData(nameof(TerminalReasons))]
    public void EveryTerminalReasonARunCanCarryIsKnownToTheAudit(string code) => Assert.True(BackupFailureCodes.IsKnown(code));
}
