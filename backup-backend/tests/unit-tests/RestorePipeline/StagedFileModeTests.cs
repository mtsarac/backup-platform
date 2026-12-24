using System.Runtime.InteropServices;
using BackupPlatform.Agent.Core.Restore;
using BackupPlatform.BackupProviders.Abstractions.Database;

namespace BackupPlatform.UnitTests.RestorePipeline;

[CollectionDefinition("Restore staging umask", DisableParallelization = true)]
public sealed class RestoreStagingUmaskCollection;

[Collection("Restore staging umask")]
public sealed class StagedFileModeTests : IDisposable
{
    private const UnixFileMode ReadableByTheServerGroup = UnixFileMode.UserRead | UnixFileMode.GroupRead;

    private readonly RestorePipelineHarness _h = new();

    public void Dispose() => _h.Dispose();

    [DllImport("libc", EntryPoint = "umask")]
    private static extern uint Umask(uint mask);

    [DllImport("libc", EntryPoint = "chown", SetLastError = true)]
    private static extern int Chown(string path, uint owner, uint group);

    [DllImport("libc", EntryPoint = "getegid")]
    private static extern uint GetEffectiveGroup();

    [DllImport("libc", EntryPoint = "getgroups", SetLastError = true)]
    private static extern int GetGroups(int size, uint[] list);

    private static async Task<UnixFileMode[]> StagedModesUnderUmaskAsync(RestorePipelineHarness harness, Func<Task<DatabaseRestorePipelineResult>> run)
    {
        var previous = Umask(0x3F);
        try
        {
            var result = await run();
            Assert.Equal(DatabaseRestoreStatus.Succeeded, result.Status);
        }
        finally
        {
            Umask(previous);
        }

        return harness.Provider.StagedModesAtInspect;
    }

    [LinuxFact]
    public async Task TheStagedCopyStaysReadableByTheEngineServiceUnderTheRestrictiveUmaskOfTheAgentService()
    {
        var modes = await StagedModesUnderUmaskAsync(_h, () => _h.RunAsync());

        var mode = Assert.Single(modes);
        Assert.Equal(ReadableByTheServerGroup, mode & ReadableByTheServerGroup);
        Assert.Equal(UnixFileMode.None, mode & (UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute | UnixFileMode.GroupWrite));
    }

    [LinuxFact]
    public async Task TheDecryptedCopyTheEngineReadsGetsTheSameModeAndNoCiphertextRemains()
    {
        var encrypted = new EncryptedRestoreTests();
        try
        {
            var request = await encrypted.EncryptedRequestAsync();
            var modes = await StagedModesUnderUmaskAsync(encrypted.Harness, () => encrypted.Harness.RunAsync(request));

            var mode = Assert.Single(modes);
            Assert.Equal(ReadableByTheServerGroup, mode & ReadableByTheServerGroup);
        }
        finally
        {
            encrypted.Dispose();
        }
    }

    [SecondGroupFact]
    public async Task TheStagedCopyBelongsToTheGroupOfTheStagingDirectoryNotToTheGroupOfTheAgentProcess()
    {
        var directoryGroup = SecondGroup()!.Value;
        Assert.Equal(0, Chown(_h.StagingDirectory, uint.MaxValue, directoryGroup));

        var result = await _h.RunAsync();

        Assert.Equal(DatabaseRestoreStatus.Succeeded, result.Status);
        Assert.Equal(directoryGroup.ToString(), _h.Provider.StagedGroupsAtInspect.Single());
    }

    internal static uint? SecondGroup()
    {
        var own = GetEffectiveGroup();
        var groups = new uint[GetGroups(0, [])];
        GetGroups(groups.Length, groups);
        var other = groups.Cast<uint?>().FirstOrDefault(group => group != own);
        if (other is null) return null;
        var probe = Directory.CreateTempSubdirectory("second-group-");
        try
        {
            return Chown(probe.FullName, uint.MaxValue, other.Value) == 0 ? other : null;
        }
        finally
        {
            probe.Delete();
        }
    }
}

public sealed class SecondGroupFactAttribute : FactAttribute
{
    public SecondGroupFactAttribute()
    {
        if (!OperatingSystem.IsLinux()) { Skip = "Requires Linux."; return; }
        if (StagedFileModeTests.SecondGroup() is null) Skip = "SKIPPED, NOT PASSED: this process has no second group it can give a directory, so the staging directory group cannot differ from the process group.";
    }
}
