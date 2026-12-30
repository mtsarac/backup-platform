namespace BackupPlatform.Api.Security;

internal static class PrivateFile
{
    public static void EnsureDirectory(string path)
    {
        try
        {
            if (!OperatingSystem.IsWindows() && Directory.Exists(path)
                && (File.GetUnixFileMode(path) & UnixFileMode.UserWrite) == 0)
                throw new InvalidOperationException($"The API user needs write access to the folder {path}.");
            Directory.CreateDirectory(path);
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        catch (UnauthorizedAccessException exception)
        {
            throw new InvalidOperationException($"The API user needs write access to the folder {path}.", exception);
        }
        catch (IOException exception)
        {
            throw new InvalidOperationException($"The folder {path} could not be created.", exception);
        }
    }

    public static async Task WriteAsync(string path, byte[] contents, CancellationToken cancellationToken)
    {
        try
        {
            var temporary = path + ".tmp";
            var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write, Share = FileShare.None };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            await using (var stream = new FileStream(temporary, options))
                await stream.WriteAsync(contents, cancellationToken);
            File.Move(temporary, path, overwrite: true);
        }
        catch (UnauthorizedAccessException exception)
        {
            var folder = Path.GetDirectoryName(path) ?? path;
            throw new InvalidOperationException($"The API user needs write access to the folder {folder}.", exception);
        }
        catch (IOException exception)
        {
            throw new InvalidOperationException($"The file {path} could not be written.", exception);
        }
    }
}
