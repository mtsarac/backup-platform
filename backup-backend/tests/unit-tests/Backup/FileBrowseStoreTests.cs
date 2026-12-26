using BackupPlatform.Api.Backups;
using BackupPlatform.Contracts.Files;
using Microsoft.Extensions.Time.Testing;

namespace BackupPlatform.UnitTests.Backup;

public sealed class FileBrowseStoreTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid OtherTenant = Guid.NewGuid();
    private static readonly Guid Agent = Guid.NewGuid();

    private static FileBrowseEntry Entry(string relative, string name = "report.pdf", long? size = 12) =>
        new() { Name = name, RelativePath = relative, SizeBytes = size };

    [Fact]
    public void A_claimed_request_completes_with_measured_round_trip()
    {
        var time = new FakeTimeProvider();
        var store = new FileBrowseStore(time);
        var created = store.Create(Tenant, Agent, FileBrowseKinds.Entries, "files", "docs");
        Assert.Equal("pending", created.Status);

        time.Advance(TimeSpan.FromMilliseconds(300));
        var claim = store.Claim(Tenant, Agent);
        Assert.NotNull(claim);
        Assert.Equal(created.Id, claim.TaskId);

        time.Advance(TimeSpan.FromMilliseconds(120));
        Assert.True(store.Complete(Tenant, Agent, created.Id,
            new FileBrowseCompletion { Succeeded = true, Entries = [Entry("docs/report.pdf")] }));

        var done = store.Get(Tenant, created.Id);
        Assert.Equal("completed", done!.Status);
        Assert.Equal(420, done.RoundTripMs);
        Assert.Equal(300, done.ClaimWaitMs);
        Assert.Equal(120, done.AgentMs);
        Assert.Single(done.Entries);
    }

    [Fact]
    public void Cross_tenant_reads_and_cross_agent_completion_are_refused()
    {
        var store = new FileBrowseStore(new FakeTimeProvider());
        var created = store.Create(Tenant, Agent, FileBrowseKinds.Entries, "files", "");
        Assert.Null(store.Get(OtherTenant, created.Id));
        Assert.Null(store.Claim(OtherTenant, Agent));
        Assert.Null(store.Claim(Tenant, Guid.NewGuid()));
        Assert.False(store.Complete(Tenant, Guid.NewGuid(), created.Id,
            new FileBrowseCompletion { Succeeded = true, Entries = [Entry("a.txt", "a.txt")] }));
        Assert.Equal("pending", store.Get(Tenant, created.Id)!.Status);
    }

    [Fact]
    public void Entries_outside_the_requested_directory_fail_the_listing()
    {
        var store = new FileBrowseStore(new FakeTimeProvider());
        var created = store.Create(Tenant, Agent, FileBrowseKinds.Entries, "files", "docs");
        _ = store.Claim(Tenant, Agent);
        Assert.True(store.Complete(Tenant, Agent, created.Id,
            new FileBrowseCompletion { Succeeded = true, Entries = [Entry("../secret.txt", "secret.txt")] }));
        var done = store.Get(Tenant, created.Id)!;
        Assert.Equal("failed", done.Status);
        Assert.Equal(FileBrowseFailureCodes.InvalidPath, done.ErrorCode);
        Assert.Empty(done.Entries);
    }

    [Fact]
    public void A_pending_request_times_out()
    {
        var time = new FakeTimeProvider();
        var store = new FileBrowseStore(time);
        var created = store.Create(Tenant, Agent, FileBrowseKinds.Roots, null, "");
        time.Advance(FileBrowseStore.PendingLifetime + TimeSpan.FromSeconds(1));
        var done = store.Get(Tenant, created.Id)!;
        Assert.Equal("failed", done.Status);
        Assert.Equal(FileBrowseFailureCodes.Timeout, done.ErrorCode);
        Assert.Null(store.Claim(Tenant, Agent));
    }

    [Fact]
    public void A_recent_completed_listing_is_served_from_the_short_cache()
    {
        var time = new FakeTimeProvider();
        var store = new FileBrowseStore(time);
        var created = store.Create(Tenant, Agent, FileBrowseKinds.Entries, "files", "docs");
        _ = store.Claim(Tenant, Agent);
        Assert.True(store.Complete(Tenant, Agent, created.Id,
            new FileBrowseCompletion { Succeeded = true, Entries = [Entry("docs/report.pdf")] }));

        var cached = store.Create(Tenant, Agent, FileBrowseKinds.Entries, "files", "docs");
        Assert.Equal("completed", cached.Status);
        Assert.True(cached.Cached);
        Assert.Equal(created.Id, cached.Id);

        time.Advance(FileBrowseStore.CacheLifetime + TimeSpan.FromSeconds(1));
        var fresh = store.Create(Tenant, Agent, FileBrowseKinds.Entries, "files", "docs");
        Assert.Equal("pending", fresh.Status);
        Assert.NotEqual(created.Id, fresh.Id);
    }

    [Fact]
    public void Creating_a_directory_passes_the_name_and_invalidates_cached_parent_listing()
    {
        var time = new FakeTimeProvider();
        var store = new FileBrowseStore(time);

        var listing = store.Create(Tenant, Agent, FileBrowseKinds.Entries, "files", "docs");
        _ = store.Claim(Tenant, Agent);
        Assert.True(store.Complete(Tenant, Agent, listing.Id,
            new FileBrowseCompletion { Succeeded = true, Entries = [Entry("docs/report.pdf")] }));

        var create = store.CreateDirectory(Tenant, Agent, "files", "docs", "new-folder");
        Assert.Equal("pending", create.Status);
        Assert.Equal(FileBrowseKinds.CreateDirectory, create.Kind);

        var claimed = store.Claim(Tenant, Agent);
        Assert.NotNull(claimed);
        Assert.Equal("new-folder", claimed.DirectoryName);
        Assert.Equal("docs", claimed.RelativePath);

        Assert.True(store.Complete(Tenant, Agent, create.Id,
            new FileBrowseCompletion
            {
                Succeeded = true,
                Entries = [new FileBrowseEntry { Name = "new-folder", RelativePath = "docs/new-folder", IsDirectory = true }]
            }));

        var after = store.Create(Tenant, Agent, FileBrowseKinds.Entries, "files", "docs");
        Assert.Equal("pending", after.Status);
        Assert.False(after.Cached);
    }
}
