using BackupPlatform.BackupProviders.Abstractions.Database;
using BackupPlatform.BackupProviders.MSSQL;
using BackupPlatform.BackupProviders.MSSQL.Restore;
using Microsoft.Extensions.Logging.Abstractions;

namespace BackupPlatform.UnitTests.MsSql;

public sealed class SqlServerRestoreVerifierTests
{
    private static readonly DatabaseConnectionSettings Unreachable = new(new DatabaseEndpoint("127.0.0.1", 1));
    private static readonly PasswordDatabaseCredential Credential = new("nobody", new DatabaseSecret("irrelevant"));

    [Theory]
    [InlineData(DatabaseFailureKind.Timeout, "timeout")]
    [InlineData(DatabaseFailureKind.PermissionDenied, "permission-denied")]
    [InlineData(DatabaseFailureKind.AuthenticationFailed, "authentication-failed")]
    [InlineData(DatabaseFailureKind.Unreachable, "connection-failed")]
    [InlineData(DatabaseFailureKind.Unexpected, "unexpected-error")]
    [InlineData(DatabaseFailureKind.InvalidConfiguration, "unexpected-error")]
    [InlineData(DatabaseFailureKind.ServerCertificateUntrusted, "server-certificate-untrusted")]
    public void EngineFailureKindsMapToStableReasonCodes(DatabaseFailureKind kind, string expected) =>
        Assert.Equal(expected, SqlServerVerificationReasons.ForKind(kind));

    [Theory]
    [InlineData(8939, "integrity-check-failed")]
    [InlineData(8928, "integrity-check-failed")]
    [InlineData(8905, "integrity-check-failed")]
    [InlineData(8906, "integrity-check-failed")]
    [InlineData(8977, "integrity-check-failed")]
    [InlineData(8979, "integrity-check-failed")]
    [InlineData(8980, "integrity-check-failed")]
    [InlineData(2575, "integrity-check-failed")]
    [InlineData(7965, "integrity-check-failed")]
    [InlineData(2531, "integrity-check-failed")]
    [InlineData(2511, "integrity-check-failed")]
    [InlineData(2512, "integrity-check-failed")]
    [InlineData(2515, "integrity-check-failed")]
    [InlineData(824, "integrity-check-failed")]
    [InlineData(823, "integrity-check-failed")]
    [InlineData(825, "integrity-check-failed")]
    [InlineData(605, "integrity-check-failed")]
    [InlineData(608, "integrity-check-failed")]
    [InlineData(-2, "integrity-check-timeout")]
    [InlineData(229, "permission-denied")]
    [InlineData(701, "unexpected-error")]
    [InlineData(8645, "unexpected-error")]
    [InlineData(1222, "unexpected-error")]
    [InlineData(1205, "unexpected-error")]
    [InlineData(1105, "unexpected-error")]
    [InlineData(10054, "connection-failed")]
    [InlineData(4060, "authentication-failed")]
    [InlineData(2513, "unexpected-error")]
    [InlineData(2517, "unexpected-error")]
    [InlineData(2518, "unexpected-error")]
    [InlineData(2520, "unexpected-error")]
    [InlineData(2526, "unexpected-error")]
    [InlineData(2528, "unexpected-error")]
    [InlineData(2530, "unexpected-error")]
    [InlineData(8907, "unexpected-error")]
    [InlineData(8908, "unexpected-error")]
    [InlineData(8902, "unexpected-error")]
    [InlineData(8911, "unexpected-error")]
    [InlineData(8920, "unexpected-error")]
    [InlineData(8921, "unexpected-error")]
    [InlineData(8922, "unexpected-error")]
    [InlineData(8950, "unexpected-error")]
    [InlineData(8955, "unexpected-error")]
    [InlineData(8966, "unexpected-error")]
    [InlineData(8967, "unexpected-error")]
    [InlineData(8975, "unexpected-error")]
    [InlineData(8983, "unexpected-error")]
    [InlineData(8986, "unexpected-error")]
    [InlineData(8987, "unexpected-error")]
    [InlineData(8991, "unexpected-error")]
    [InlineData(8999, "unexpected-error")]
    [InlineData(8931, "integrity-check-failed")]
    [InlineData(8951, "integrity-check-failed")]
    [InlineData(8995, "integrity-check-failed")]
    [InlineData(8998, "integrity-check-failed")]
    public void IntegrityFailuresNameTheirRealCause(int number, string expected)
    {
        var check = SqlServerRestoreVerifier.IntegrityCheckFrom([number]);

        Assert.Equal((RestoreVerificationCheck.Integrity, false, expected), (check.CheckId, check.Passed, check.ReasonCode));
    }

    [Theory]
    [InlineData(new[] { 2575, 7965, 8905, 8989, 8958 }, "integrity-check-failed")]
    [InlineData(new[] { 1205, 2575, 8990 }, "integrity-check-failed")]
    [InlineData(new[] { 701, 8905, 8954, 8989 }, "integrity-check-failed")]
    [InlineData(new[] { 2575, 7965 }, "integrity-check-failed")]
    [InlineData(new[] { 8939, 10054 }, "integrity-check-failed")]
    [InlineData(new[] { 2575, 10054 }, "integrity-check-failed")]
    [InlineData(new[] { 8939, -2 }, "integrity-check-failed")]
    [InlineData(new[] { 8939, 229 }, "integrity-check-failed")]
    [InlineData(new[] { 701, 8921 }, "unexpected-error")]
    [InlineData(new[] { 701, 8645 }, "unexpected-error")]
    [InlineData(new[] { 701, -2 }, "integrity-check-timeout")]
    [InlineData(new[] { 10054, 229 }, "permission-denied")]
    [InlineData(new[] { 4060, 10054 }, "authentication-failed")]
    public void IntegrityCheckOverSeveralErrorsNamesTheirRealCause(int[] numbers, string expected)
    {
        var check = SqlServerRestoreVerifier.IntegrityCheckFrom(numbers);

        Assert.Equal((RestoreVerificationCheck.Integrity, false, expected), (check.CheckId, check.Passed, check.ReasonCode));
    }

    [Fact]
    public async Task OnlyTheVerificationKindCanBeDroppedAndNothingIsContactedForTheOther()
    {
        var provider = new SqlServerRestoreProvider(NullLogger<SqlServerRestoreProvider>.Instance);

        var result = await provider.DropDatabaseAsync(
            Unreachable, Credential, new DatabaseDropRequest("bp_old_0123456789abcdef0123456789abcdef", DatabaseDropKind.RollbackCopy), CancellationToken.None);

        Assert.Equal(new DatabaseDropResult(DatabaseDropOutcome.Failed, "unsupported-kind"), result);
    }

    [Fact]
    public async Task AnUnreachableServerIsAFailedDropAndAFailedFirstCheckNotAnException()
    {
        var provider = new SqlServerRestoreProvider(NullLogger<SqlServerRestoreProvider>.Instance);
        var name = RestoreDatabaseNames.NewVerificationName();

        var drop = await provider.DropDatabaseAsync(Unreachable, Credential, new DatabaseDropRequest(name, DatabaseDropKind.VerificationDatabase), CancellationToken.None);
        var report = await provider.VerifyDatabaseAsync(Unreachable, Credential, new RestoreVerificationRequest(name), CancellationToken.None);

        Assert.Equal(DatabaseDropOutcome.Failed, drop.Outcome);
        Assert.Equal("connection-failed", drop.ReasonCode);
        var check = Assert.Single(report.Checks);
        Assert.Equal((RestoreVerificationCheck.DatabaseOnline, false, "connection-failed"), (check.CheckId, check.Passed, check.ReasonCode));
        Assert.False(report.Passed);
    }
}
