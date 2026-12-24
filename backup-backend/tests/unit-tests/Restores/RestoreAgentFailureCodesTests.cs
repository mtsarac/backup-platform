using BackupPlatform.Agent.Core.Restore;
using BackupPlatform.Application.Restores;
using BackupPlatform.Contracts.Restores;
using BackupPlatform.Domain.Restores;

namespace BackupPlatform.UnitTests;

public sealed class RestoreAgentFailureCodesTests
{
    public static TheoryData<string> Codes => [.. RestoreAgentFailureCodes.Reportable];

    [Theory]
    [MemberData(nameof(Codes))]
    public void TheServerAcceptsEveryCodeTheAgentReports(string code)
    {
        var completion = RestoreInputValidation.ToCompletion(new RestoreTaskCompletionRequest
        {
            LeaseToken = Guid.NewGuid(), Status = "Failed", FailureCode = code, TargetState = "NotModified"
        });

        Assert.Equal((RestoreStatus.Failed, code), (completion.Status, completion.FailureCode));
    }

    [Theory]
    [MemberData(nameof(Codes))]
    public void EveryCodeTheAgentReportsNamesItsCause(string code)
    {
        if (code == RestoreAgentFailureCodes.InternalError) return;

        Assert.NotEqual(RestoreService.Reason("not-a-code"), RestoreService.Reason(code));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("bogus")]
    [InlineData("internalerror")]
    [InlineData("SQLRESTOREFAILED")]
    [InlineData(" SqlRestoreFailed")]
    [InlineData(RestoreFailureCodes.Cancelled)]
    [InlineData(RestoreFailureCodes.AgentLost)]
    [InlineData(RestoreFailureCodes.NotClaimed)]
    public void TheServerRefusesAnyOtherFailureCode(string? code) => Assert.Throws<ArgumentException>(() => RestoreInputValidation.ToCompletion(
        new RestoreTaskCompletionRequest { LeaseToken = Guid.NewGuid(), Status = "Failed", FailureCode = code, TargetState = "NotModified" }));
}
