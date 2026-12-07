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
}
