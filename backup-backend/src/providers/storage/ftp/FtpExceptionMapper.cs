using System.Net.Sockets;
using System.Security.Authentication;
using BackupPlatform.StorageProviders.Abstractions;
using FluentFTP.Exceptions;

namespace BackupPlatform.StorageProviders.Ftp;

public static class FtpExceptionMapper
{
    public static StorageException Map(Exception exception, StorageException? certificateFailure = null)
    {
        ArgumentNullException.ThrowIfNull(exception);
        if (exception is StorageException alreadyMapped) return alreadyMapped;
        if (certificateFailure is not null && (exception is AuthenticationException || HasAuthentication(exception))) return certificateFailure;
        if (SessionReuse(exception))
            return new StorageException(StorageFailureKind.TlsSessionReuseRequired, "The FTPS server requires TLS session reuse on the data connection. Enter the server's host name instead of its IP address.", exception);
        if (exception is FtpSecurityNotAvailableException security)
            return new StorageException(StorageFailureKind.TlsNotOffered, "The FTP server does not offer TLS.", security);
        if (exception is FtpAuthenticationException authentication)
            return new StorageException(StorageFailureKind.AuthenticationFailed, "The FTP credentials were rejected.", authentication);
        if (exception is FtpCommandException command)
            return MapCommand(command);
        if (exception is FtpException ftp) return new StorageException(StorageFailureKind.Io, "The FTP server could not be read or written.", ftp);
        if (exception is OperationCanceledException or TimeoutException)
            return new StorageException(StorageFailureKind.Timeout, "The FTP server did not answer in time.", exception);
        if (exception is AuthenticationException authenticationException)
            return new StorageException(StorageFailureKind.NetworkUnavailable, "The FTP TLS connection failed.", authenticationException);
        if (exception is IOException io)
            return new StorageException(StorageFailureKind.NetworkUnavailable, "The FTP connection was lost.", io);
        if (exception is SocketException socket)
            return new StorageException(StorageFailureKind.NetworkUnavailable, "The FTP server could not be reached.", socket);
        return new StorageException(StorageFailureKind.Io, "The FTP operation failed.", exception);
    }

    private static StorageException MapCommand(FtpCommandException command)
    {
        var code = command.CompletionCode;
        var message = command.Message ?? string.Empty;
        if (code is "530" or "430" or "503" || message.Contains("login", StringComparison.OrdinalIgnoreCase) || message.Contains("password", StringComparison.OrdinalIgnoreCase))
            return new StorageException(StorageFailureKind.AuthenticationFailed, "The FTP credentials were rejected.", command);
        if (code is "552" or "452" || message.Contains("disk full", StringComparison.OrdinalIgnoreCase) || message.Contains("quota", StringComparison.OrdinalIgnoreCase)
            || message.Contains("failure writing", StringComparison.OrdinalIgnoreCase))
            return new StorageException(StorageFailureKind.InsufficientSpace, "The FTP server has no space left.", command);
        if (message.Contains("permission", StringComparison.OrdinalIgnoreCase) || message.Contains("access denied", StringComparison.OrdinalIgnoreCase)
            || message.Contains("not allowed", StringComparison.OrdinalIgnoreCase))
            return new StorageException(StorageFailureKind.AccessDenied, "The FTP server refused access.", command);
        if (message.Contains("exist", StringComparison.OrdinalIgnoreCase)
            && !message.Contains("not exist", StringComparison.OrdinalIgnoreCase) && !message.Contains("no such", StringComparison.OrdinalIgnoreCase))
            return new StorageException(StorageFailureKind.AlreadyExists, "An object already exists under this key.", command);
        if (code is "550" or "553" or "450")
        {
            if (message.Contains("no such", StringComparison.OrdinalIgnoreCase)
                || message.Contains("not exist", StringComparison.OrdinalIgnoreCase)
                || message.Contains("not found", StringComparison.OrdinalIgnoreCase))
                return new StorageException(StorageFailureKind.NotFound, "The stored object does not exist.", command);
            return new StorageException(StorageFailureKind.AccessDenied, "The FTP server refused access.", command);
        }
        return new StorageException(StorageFailureKind.Io, "The FTP server refused the command.", command);
    }

    private static bool HasAuthentication(Exception exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
            if (current is AuthenticationException) return true;
        return false;
    }

    private static bool SessionReuse(Exception exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current.Message.Contains("session reuse", StringComparison.OrdinalIgnoreCase)) return true;
            if (current is FtpCommandException command && (command.CompletionCode == "522" || command.Message?.Contains("session reuse", StringComparison.OrdinalIgnoreCase) == true))
                return true;
            if (current is AuthenticationException authentication && authentication.Message.Contains("SSL connection failed", StringComparison.OrdinalIgnoreCase)
                && authentication.InnerException?.Message.Contains("session reuse", StringComparison.OrdinalIgnoreCase) == true)
                return true;
        }
        return false;
    }
}
