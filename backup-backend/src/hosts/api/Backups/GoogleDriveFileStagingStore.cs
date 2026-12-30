using System.Buffers;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using BackupPlatform.StorageProviders.Abstractions;
using BackupPlatform.StorageProviders.Abstractions.FileSystem;
using BackupPlatform.StorageProviders.GoogleDrive;
using Microsoft.Extensions.Options;

namespace BackupPlatform.Api.Backups;

public sealed class GoogleDriveFileStagingStore(IOptions<GoogleDrivePlatformOptions> options,
    TimeProvider time, ILogger<GoogleDriveFileStagingStore> logger) : IGoogleDriveStagingStore, IHostedService
{
    private const UnixFileMode PrivateFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;
    private const UnixFileMode PrivateDirectory = PrivateFile | UnixFileMode.UserExecute;
    private const int CurrentDirectory = -100;
    private const int NoFollow = 0x100;
    private const uint UserId = 0x8;
    private readonly string _directory = Path.Combine(
        Path.GetFullPath(string.IsNullOrWhiteSpace(options.Value.StagingDirectory) ? Path.GetTempPath() : options.Value.StagingDirectory),
        "backup-platform-drive-staging");

    public Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            EnsurePrivateDirectory();
            var cutoff = time.GetUtcNow().UtcDateTime - options.Value.UploadTimeout;
            foreach (var file in new DirectoryInfo(_directory).EnumerateFiles("*.stage"))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (Guid.TryParseExact(Path.GetFileNameWithoutExtension(file.Name), "N", out _)
                    && (file.Attributes & FileAttributes.ReparsePoint) == 0 && file.LastWriteTimeUtc < cutoff)
                    Delete(file.FullName);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(error, "Google Drive staging startup cleanup failed.");
        }
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public async Task<GoogleDriveStagedFile> StageAsync(Stream content, long expectedLength, ContentChecksum checksum, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var path = Path.Combine(_directory, $"{Guid.NewGuid():N}.stage");
        var created = false;
        try
        {
            EnsurePrivateDirectory();
            var free = FileSystemCapacity.Query(_directory).FreeBytes;
            if (expectedLength > free - options.Value.MinStagingFreeBytes)
                throw new StorageException(StorageFailureKind.InsufficientSpace, "Google Drive staging capacity is exhausted.");

            var fileOptions = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Options = FileOptions.Asynchronous };
            if (!OperatingSystem.IsWindows()) fileOptions.UnixCreateMode = PrivateFile;
            await using (var output = new FileStream(path, fileOptions))
            {
                created = true;
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                var buffer = ArrayPool<byte>.Shared.Rent(65536);
                try
                {
                    var remaining = expectedLength;
                    int read;
                    while ((read = await content.ReadAsync(buffer.AsMemory(), token)) != 0)
                    {
                        remaining -= read;
                        if (remaining < 0) throw IntegrityFailure();
                        hash.AppendData(buffer, 0, read);
                        await output.WriteAsync(buffer.AsMemory(0, read), token);
                    }
                    if (remaining != 0 || !ContentChecksum.Sha256(hash.GetHashAndReset()).Equals(checksum)) throw IntegrityFailure();
                }
                finally { ArrayPool<byte>.Shared.Return(buffer); }
            }
            return new GoogleDriveStagedFile(path, () => Delete(path));
        }
        catch (Exception error)
        {
            if (created) Delete(path);
            if (error is IOException or UnauthorizedAccessException)
                throw new StorageException(StorageFailureKind.Io, "Google Drive staging is unavailable.", error);
            throw;
        }
    }

    private void EnsurePrivateDirectory()
    {
        if (OperatingSystem.IsWindows()) RequirePrivateWindowsDirectory(new DirectoryInfo(_directory));
        else
        {
            Directory.CreateDirectory(_directory, PrivateDirectory);
            if (StatX(CurrentDirectory, _directory, NoFollow, UserId, out var status) != 0 || status.UserId != GetEffectiveUserId()
                || File.GetUnixFileMode(_directory) != PrivateDirectory)
                throw new UnauthorizedAccessException("Google Drive staging directory must be private and owned by the service.");
        }
        if ((File.GetAttributes(_directory) & FileAttributes.ReparsePoint) != 0)
            throw new UnauthorizedAccessException("Google Drive staging directory cannot be a link.");
    }

    [SupportedOSPlatform("windows")]
    private static void RequirePrivateWindowsDirectory(DirectoryInfo directory)
    {
        using var identity = WindowsIdentity.GetCurrent();
        var owner = identity.User!;
        if (!directory.Exists)
        {
            var security = new DirectorySecurity();
            security.SetOwner(owner);
            security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            security.AddAccessRule(new FileSystemAccessRule(owner, FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
            directory.Create(security);
        }
        var access = directory.GetAccessControl();
        if (!owner.Equals(access.GetOwner(typeof(SecurityIdentifier))) || access.GetAccessRules(true, true, typeof(SecurityIdentifier))
                .OfType<FileSystemAccessRule>().Any(rule => rule.AccessControlType == AccessControlType.Allow && !owner.Equals(rule.IdentityReference)
                    && rule.IdentityReference is SecurityIdentifier sid && !sid.IsWellKnown(WellKnownSidType.LocalSystemSid)
                    && !sid.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid)))
            throw new UnauthorizedAccessException("Google Drive staging directory must be private.");
    }

    private void Delete(string path)
    {
        try { File.Delete(path); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(error, "Google Drive temporary upload file could not be removed.");
        }
    }

    private static StorageException IntegrityFailure() => new(StorageFailureKind.IntegrityMismatch, "Staged content does not match its expected length and checksum.");

    [StructLayout(LayoutKind.Explicit, Size = 256)]
    private struct FileStatus
    {
        [FieldOffset(20)] internal uint UserId;
    }

    [DllImport("libc", EntryPoint = "statx")]
    private static extern int StatX(int directory, [MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags, uint mask, out FileStatus status);

    [DllImport("libc", EntryPoint = "geteuid")]
    private static extern uint GetEffectiveUserId();
}
