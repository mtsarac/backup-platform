using System.Net.Sockets;
using System.Security.Authentication;
using BackupPlatform.BackupProviders.Abstractions.Database;
using BackupPlatform.BackupProviders.PostgreSql;
using BackupPlatform.BackupProviders.PostgreSql.Connectivity;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

namespace BackupPlatform.UnitTests.PostgreSql;

public sealed class PostgreSqlConnectionFailureTests
{
    public static TheoryData<string, Exception, DatabaseFailureKind> Failures => new()
    {
        {
            "an untrusted server certificate (VerifyFull)",
            new NpgsqlException("Exception while performing SSL handshake",
                new AuthenticationException("The remote certificate was rejected by the provided RemoteCertificateValidationCallback.")),
            DatabaseFailureKind.ServerCertificateUntrusted
        },
        {
            "a wrong password",
            new PostgresException("password authentication failed", "FATAL", "FATAL", PostgresErrorCodes.InvalidPassword),
            DatabaseFailureKind.AuthenticationFailed
        },
        {
            "a missing database",
            new PostgresException("database does not exist", "FATAL", "FATAL", PostgresErrorCodes.InvalidCatalogName),
            DatabaseFailureKind.InvalidConfiguration
        },
        {
            "a closed port",
            new NpgsqlException("Failed to connect to 127.0.0.1:5432", new SocketException()),
            DatabaseFailureKind.Unreachable
        }
    };

    [Theory]
    [MemberData(nameof(Failures))]
    public void ConnectionFailuresAreClassifiedAndOnlyAnUntrustedCertificateIsTheCertificateKind(string scenario, Exception exception, DatabaseFailureKind expected)
    {
        var translated = PostgreSqlSession.Translate(NullLogger.Instance, "connect", exception, timedOut: false);

        Assert.True(expected == translated.Kind, scenario);
        Assert.Same(exception, translated.InnerException);
    }

    [Fact]
    public void AnUntrustedCertificateGetsItsOwnReasonAndCauseForBackupPreChecksAndRestores()
    {
        var error = new DatabaseProviderException(DatabaseFailureKind.ServerCertificateUntrusted, "The server's certificate could not be verified.");

        var backup = PostgreSqlFailures.FromConnection(error);
        var restore = PostgreSqlRestoreProvider.Failure(error, RestoreFailureKind.PreCheckFailed, RestoreExecutionStage.PreparingTarget);

        Assert.Equal((PostgreSqlReasons.ServerCertificateUntrusted, BackupFailureCause.ServerCertificateUntrusted), (backup.ReasonCode, backup.Cause));
        Assert.Equal((PostgreSqlReasons.ServerCertificateUntrusted, BackupFailureCause.ServerCertificateUntrusted), (restore.ReasonCode, restore.Cause));
    }

    [Fact]
    public void AServerWithoutTlsGetsItsOwnReasonAndCause()
    {
        var error = new DatabaseProviderException(DatabaseFailureKind.ServerTlsUnavailable, "no TLS");

        var backup = PostgreSqlFailures.FromConnection(error);
        var restore = PostgreSqlRestoreProvider.Failure(error, RestoreFailureKind.PreCheckFailed, RestoreExecutionStage.PreparingTarget);

        Assert.Equal(("server_tls_unavailable", BackupFailureCause.ServerTlsUnavailable), (backup.ReasonCode, backup.Cause));
        Assert.Equal(("server_tls_unavailable", BackupFailureCause.ServerTlsUnavailable), (restore.ReasonCode, restore.Cause));
        Assert.Equal("server_tls_unavailable", BackupPlatform.BackupProviders.PostgreSql.Restore.PostgreSqlRestoreVerifier.ReasonFor(error, "unexpected"));
    }

    [Theory]
    [MemberData(nameof(Failures))]
    public void BackupAndRestoreNameTheSameCauseForTheSameFailure(string scenario, Exception exception, DatabaseFailureKind expected)
    {
        var error = PostgreSqlSession.Translate(NullLogger.Instance, "connect", exception, timedOut: false);

        var backup = PostgreSqlFailures.FromConnection(error);
        var restore = PostgreSqlRestoreProvider.Failure(error, RestoreFailureKind.PreCheckFailed, RestoreExecutionStage.PreparingTarget);

        Assert.Equal((scenario, expected, backup.ReasonCode, backup.Cause), (scenario, error.Kind, restore.ReasonCode, restore.Cause));
    }

    [Theory]
    [InlineData(DatabaseFailureKind.InvalidConfiguration, BackupFailureCause.InvalidConfiguration)]
    [InlineData(DatabaseFailureKind.ServerTlsUnavailable, BackupFailureCause.ServerTlsUnavailable)]
    public void ARestoreNamesBadSettingsAndAMissingTlsOfferAsBackupDoes(DatabaseFailureKind kind, BackupFailureCause cause)
    {
        var restore = PostgreSqlRestoreProvider.Failure(new DatabaseProviderException(kind, "no"), RestoreFailureKind.PreCheckFailed, RestoreExecutionStage.PreparingTarget);

        Assert.Equal(cause, restore.Cause);
    }

    [Fact]
    public void AnUnmappedRestoreFailureIsUnexpectedNotAnUnreachableServer()
    {
        var restore = PostgreSqlRestoreProvider.Failure(new DatabaseProviderException(DatabaseFailureKind.Unexpected, "boom"), RestoreFailureKind.SqlRestoreFailed, RestoreExecutionStage.Restoring);
        var unreachable = PostgreSqlRestoreProvider.Failure(new DatabaseProviderException(DatabaseFailureKind.Unreachable, "down"), RestoreFailureKind.SqlRestoreFailed, RestoreExecutionStage.Restoring);

        Assert.Equal((PostgreSqlReasons.UnexpectedError, BackupFailureCause.Unclassified), (restore.ReasonCode, restore.Cause));
        Assert.Equal((PostgreSqlReasons.ServerUnreachable, BackupFailureCause.DatabaseUnavailable), (unreachable.ReasonCode, unreachable.Cause));
    }

    [Fact]
    public void VerificationReportsAnUntrustedCertificateRatherThanAGenericFailure()
    {
        var error = new DatabaseProviderException(DatabaseFailureKind.ServerCertificateUntrusted, "certificate rejected");
        Assert.Equal("server-certificate-untrusted", BackupPlatform.BackupProviders.PostgreSql.Restore.PostgreSqlRestoreVerifier.ReasonFor(error, "unexpected"));
    }
}
