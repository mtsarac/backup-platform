using System.Runtime.Versioning;
using System.Security.Cryptography;
using BackupPlatform.Agent.Core.Identity;

namespace BackupPlatform.Agent.Platform.Windows.Identity;

[SupportedOSPlatform("windows")]
public sealed class WindowsAgentCredentialStore : IAgentCredentialStore
{
    internal static readonly byte[] Entropy = "backup-platform/agent/identity/v1"u8.ToArray();
    private readonly WindowsStoreDirectory _directory;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public WindowsAgentCredentialStore(string directory)
    {
        _directory = new WindowsStoreDirectory(directory);
    }

    public static string DefaultDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "BackupAgent");

    public void PrepareEnrollmentDirectory()
    {
        _directory.Prepare(create: true);
        var leasePath = Path.Combine(_directory.Location, ".enrollment.lock");
        if (WindowsStoreDirectory.IsReparsePoint(leasePath) is not null)
        {
            _directory.VerifyIdentityFile(leasePath);
        }
    }

    public async Task<AgentLocalIdentity?> LoadAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!_directory.Prepare(create: false))
            {
                return null;
            }
            if (WindowsStoreDirectory.IsReparsePoint(_directory.FilePath) is null)
            {
                return null;
            }
            _directory.VerifyIdentityFile(_directory.FilePath);
            byte[] protectedData;
            await using (var stream = new FileStream(_directory.FilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, useAsync: true))
            {
                protectedData = new byte[stream.Length];
                await stream.ReadExactlyAsync(protectedData, cancellationToken).ConfigureAwait(false);
            }
            byte[] plain;
            try
            {
                plain = ProtectedData.Unprotect(protectedData, Entropy, DataProtectionScope.CurrentUser);
            }
            catch (CryptographicException exception)
            {
                throw new AgentCredentialStoreException("The agent identity could not be decrypted for this account.", exception);
            }
            try
            {
                return AgentLocalIdentitySerializer.Deserialize(plain);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(plain);
            }
        }
        catch (IOException exception)
        {
            throw new AgentCredentialStoreException("The agent identity file could not be read.", exception);
        }
        catch (UnauthorizedAccessException exception)
        {
            throw new AgentCredentialStoreException("Access to the agent identity file was denied.", exception);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SaveAsync(AgentLocalIdentity identity, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(identity);
        var plain = AgentLocalIdentitySerializer.Serialize(identity);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        string? temporary = null;
        try
        {
            _directory.Prepare(create: true);
            var protectedData = ProtectedData.Protect(plain, Entropy, DataProtectionScope.CurrentUser);
            temporary = Path.Combine(_directory.Location, $"{WindowsStoreDirectory.TemporaryPrefix}{Guid.NewGuid():N}{WindowsStoreDirectory.TemporarySuffix}");
            await using (var stream = new FileStream(temporary, new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                Share = FileShare.None,
                Options = FileOptions.WriteThrough
            }))
            {
                await stream.WriteAsync(protectedData, cancellationToken).ConfigureAwait(false);
                stream.Flush(flushToDisk: true);
            }
            if (WindowsStoreDirectory.IsReparsePoint(_directory.FilePath) is true)
            {
                throw new AgentCredentialStoreException("The agent identity location must not be a symbolic link or junction.");
            }
            await MoveIntoPlaceAsync(temporary, _directory.FilePath, cancellationToken).ConfigureAwait(false);
            temporary = null;
        }
        catch (IOException exception)
        {
            throw new AgentCredentialStoreException("The agent identity file could not be written.", exception);
        }
        catch (UnauthorizedAccessException exception)
        {
            throw new AgentCredentialStoreException("Access to the agent identity directory was denied.", exception);
        }
        finally
        {
            if (temporary is not null)
            {
                try
                {
                    File.Delete(temporary);
                }
                catch (IOException)
                {
                }
            }
            CryptographicOperations.ZeroMemory(plain);
            _gate.Release();
        }
    }

    public async Task DeleteAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_directory.Prepare(create: false))
            {
                if (WindowsStoreDirectory.IsReparsePoint(_directory.FilePath) is true)
                {
                    throw new AgentCredentialStoreException("The agent identity location must not be a symbolic link or junction.");
                }
                File.Delete(_directory.FilePath);
            }
        }
        catch (IOException exception)
        {
            throw new AgentCredentialStoreException("The agent identity file could not be removed.", exception);
        }
        catch (UnauthorizedAccessException exception)
        {
            throw new AgentCredentialStoreException("Access to the agent identity file was denied.", exception);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static async Task MoveIntoPlaceAsync(string source, string destination, CancellationToken cancellationToken)
    {
        const int attempts = 25;
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                File.Move(source, destination, overwrite: true);
                return;
            }
            catch (Exception exception) when (attempt < attempts && exception is IOException or UnauthorizedAccessException)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(Random.Shared.Next(10, 60)), cancellationToken).ConfigureAwait(false);
            }
        }
    }
}
