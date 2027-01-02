using BackupPlatform.BackupProviders.FileSystem;
using BackupPlatform.StorageProviders.Abstractions;
using BackupPlatform.StorageProviders.Abstractions.FileSystem;

namespace BackupPlatform.Agent.Platform.Windows.Tests;

public sealed class WindowsStorageConfinementTests
{
    private sealed class GuardedProvider(string root, Func<Action>? beginWriteGuard = null)
        : FileSystemStorageProvider(StorageProviderId.Local, StorageTopology.AgentDirect, root, beginWriteGuard: beginWriteGuard);

    private static string TemporaryName(string finalName) => $".{TemporaryObjectName.Tag(finalName)}.{new string('a', 32)}.partial";

    private static async Task<Exception?> WriteAsync(IStorageProvider provider, string key, StoragePutOptions? options = null)
    {
        try
        {
            await using var stream = new MemoryStream("payload"u8.ToArray());
            await provider.PutAsync(new StorageObjectKey(key), stream, options ?? new StoragePutOptions(StorageOverwritePolicy.Fail), null, CancellationToken.None);
            return null;
        }
        catch (Exception error)
        {
            return error;
        }
    }

    [WindowsFact]
    public async Task A_descendant_replaced_by_a_junction_between_the_walk_and_the_write_keeps_the_object_inside_the_root()
    {
        using var parent = new TestDirectory();
        var root = parent.CreateDirectory("allowed");
        var outside = parent.CreateDirectory("outside");
        var sub = parent.CreateDirectory("allowed", "sub");
        var moved = parent.Combine("allowed", "sub-moved");
        var temporaryName = TemporaryName("object.bin");

        var provider = new GuardedProvider(root);
        var options = new StoragePutOptions(StorageOverwritePolicy.Fail)
        {
            Checkpoint = new StorageTransferCheckpoint(0, temporaryName),
            RecordCheckpointAsync = (_, _) =>
            {
                if (!Directory.Exists(moved))
                {
                    Directory.Move(sub, moved);
                    Links.Junction(sub, outside);
                }

                return Task.CompletedTask;
            }
        };

        var error = await WriteAsync(provider, "sub/object.bin", options);

        Assert.Null(error);
        Assert.True(File.Exists(Path.Combine(moved, "object.bin")));
        Assert.False(File.Exists(Path.Combine(outside, "object.bin")));
        Assert.Empty(Directory.GetFileSystemEntries(outside));
    }

    [WindowsFact]
    public async Task A_descendant_junction_reached_by_the_walk_is_refused()
    {
        using var parent = new TestDirectory();
        var root = parent.CreateDirectory("allowed");
        var outside = parent.CreateDirectory("outside");
        var sub = parent.CreateDirectory("allowed", "sub");

        var provider = new GuardedProvider(root, () =>
        {
            Directory.Delete(sub);
            Links.Junction(sub, outside);
            return () => { };
        });

        var error = await WriteAsync(provider, "sub/object.bin");

        var storage = Assert.IsType<StorageException>(error);
        Assert.Equal(StorageFailureKind.FolderIsLink, storage.Kind);
        Assert.Empty(Directory.GetFileSystemEntries(outside));
    }

    [WindowsFact]
    public async Task A_root_replaced_by_a_junction_after_approval_is_refused_at_write_time()
    {
        using var parent = new TestDirectory();
        var root = parent.CreateDirectory("allowed");
        var outside = parent.CreateDirectory("outside");

        var approved = FileSourceBrowser.ResolveAllowed(new Dictionary<string, FileSystemRoot> { ["files"] = new FileSystemRoot(root) }, root);
        Assert.NotNull(approved);
        var provider = new GuardedProvider(approved!, () =>
        {
            Directory.Delete(root);
            Links.Junction(root, outside);
            return () => { };
        });

        var error = await WriteAsync(provider, "sub/object.bin");

        var storage = Assert.IsType<StorageException>(error);
        Assert.Equal(StorageFailureKind.FolderIsLink, storage.Kind);
        Assert.False(File.Exists(Path.Combine(outside, "sub", "object.bin")));
    }

    [WindowsFact]
    public async Task A_leaf_replaced_by_a_junction_before_open_is_refused()
    {
        using var parent = new TestDirectory();
        var root = parent.CreateDirectory("allowed");
        var outside = parent.CreateDirectory("outside");
        parent.CreateDirectory("allowed", "sub");
        var temporaryName = TemporaryName("object.bin");

        var provider = new GuardedProvider(root);
        var options = new StoragePutOptions(StorageOverwritePolicy.Fail)
        {
            Checkpoint = new StorageTransferCheckpoint(0, temporaryName),
            RecordCheckpointAsync = (_, _) =>
            {
                Links.Junction(Path.Combine(root, "sub", temporaryName), outside);
                return Task.CompletedTask;
            }
        };

        var error = await WriteAsync(provider, "sub/object.bin", options);

        var storage = Assert.IsType<StorageException>(error);
        Assert.Equal(StorageFailureKind.AccessDenied, storage.Kind);
        Assert.Empty(Directory.GetFileSystemEntries(outside));
    }

    [WindowsFact]
    public void Publishing_through_the_opened_directory_does_not_follow_a_swapped_descendant()
    {
        using var parent = new TestDirectory();
        var root = parent.CreateDirectory("allowed");
        var outside = parent.CreateDirectory("outside");
        var sub = parent.CreateDirectory("allowed", "sub");
        var moved = parent.Combine("allowed", "sub-moved");
        var temporaryName = TemporaryName("object.bin");

        using var confined = ConfinedDirectory.Open(root);
        confined.EnsureDirectory(["sub"]);
        File.WriteAllText(Path.Combine(sub, temporaryName), "payload");
        Directory.Move(sub, moved);
        Links.Junction(sub, outside);

        confined.Publish(temporaryName, "object.bin", replace: false);
        File.WriteAllText(Path.Combine(moved, temporaryName), "second");
        confined.Publish(temporaryName, "object.bin", replace: true);

        Assert.Equal("second", File.ReadAllText(Path.Combine(moved, "object.bin")));
        Assert.False(File.Exists(Path.Combine(outside, "object.bin")));
    }

    [WindowsFact]
    public void Deleting_through_the_opened_directory_does_not_follow_a_swapped_descendant()
    {
        using var parent = new TestDirectory();
        var root = parent.CreateDirectory("allowed");
        var outside = parent.CreateDirectory("outside");
        var sub = parent.CreateDirectory("allowed", "sub");
        var moved = parent.Combine("allowed", "sub-moved");
        var temporaryName = TemporaryName("object.bin");
        var sentinel = Path.Combine(outside, temporaryName);
        File.WriteAllText(sentinel, "outside");

        using var confined = ConfinedDirectory.Open(root);
        confined.EnsureDirectory(["sub"]);
        Directory.Move(sub, moved);
        Links.Junction(sub, outside);
        File.WriteAllText(Path.Combine(moved, temporaryName), "partial");

        confined.DeleteQuietly(temporaryName);

        Assert.True(File.Exists(sentinel));
        Assert.False(File.Exists(Path.Combine(moved, temporaryName)));
    }

    [WindowsFact]
    public void Reading_the_timestamp_through_the_opened_directory_does_not_follow_a_swapped_descendant()
    {
        using var parent = new TestDirectory();
        var root = parent.CreateDirectory("allowed");
        var outside = parent.CreateDirectory("outside");
        var sub = parent.CreateDirectory("allowed", "sub");
        var moved = parent.Combine("allowed", "sub-moved");
        var finalName = "object.bin";
        var inside = Path.Combine(sub, finalName);
        File.WriteAllText(inside, "inside");
        var expected = new DateTime(2024, 5, 6, 7, 8, 9, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(inside, expected);
        var decoy = Path.Combine(outside, finalName);
        File.WriteAllText(decoy, "outside");
        File.SetLastWriteTimeUtc(decoy, expected.AddDays(1));

        using var confined = ConfinedDirectory.Open(root);
        confined.EnsureDirectory(["sub"]);
        Directory.Move(sub, moved);
        Links.Junction(sub, outside);

        Assert.Equal(expected, confined.GetLastWriteTimeUtc(finalName));
    }
}
