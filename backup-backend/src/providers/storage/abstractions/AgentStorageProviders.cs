namespace BackupPlatform.StorageProviders.Abstractions;

public static class AgentStorageProviders
{
    public const string Local = "local";
    public const string Central = "central";
    public const string Sftp = "sftp";
    public const string GoogleDrive = "google-drive";
    public const string S3 = "s3";
    public const string Smb = "smb";
    public const string Ftp = "ftp";

    public static bool AgentExecuted([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] string? provider) => provider is Sftp or GoogleDrive or Smb or Ftp;
    public static bool AgentTransfer([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] string? provider) => provider is Sftp or GoogleDrive or S3 or Smb or Ftp;

    public static bool External([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] string? provider) => provider is Sftp or GoogleDrive or S3 or Smb or Ftp;
}
