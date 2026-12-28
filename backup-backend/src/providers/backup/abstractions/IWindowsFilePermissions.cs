namespace BackupPlatform.BackupProviders.Abstractions;

public interface IWindowsFilePermissions
{
    string CaptureAccessControl(string path, bool isDirectory);

    void ValidateAccessControl(string descriptor);

    void ApplyAccessControl(string path, bool isDirectory, string descriptor);

    void CreatePrivateDirectory(string path);
}
