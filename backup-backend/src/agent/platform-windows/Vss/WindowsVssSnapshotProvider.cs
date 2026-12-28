using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using BackupPlatform.SnapshotProviders.Abstractions;

namespace BackupPlatform.Agent.Platform.Windows.Vss;

[SupportedOSPlatform("windows")]
public sealed class WindowsVssSnapshotProvider : ISnapshotProvider, ISnapshotSweeper
{
    private const string LedgerDirectory = ".bp-vss";
    private const string LedgerExtension = ".owned";
    private static readonly Regex VolumeRoot = new("^[A-Za-z]:[\\\\/]$", RegexOptions.CultureInvariant | RegexOptions.Compiled, TimeSpan.FromSeconds(1));
    private static readonly Regex SnapshotName = new("^[a-zA-Z0-9][a-zA-Z0-9_-]{0,63}$", RegexOptions.CultureInvariant | RegexOptions.Compiled, TimeSpan.FromSeconds(1));
    private static readonly Lazy<int> ProcessSecurity = new(() => VssNative.CoInitializeSecurity(IntPtr.Zero, -1, IntPtr.Zero, IntPtr.Zero, 6 , 2 , IntPtr.Zero, 0, IntPtr.Zero));
    private static readonly ConcurrentDictionary<Guid, byte> Live = new();

    public SnapshotKind Kind => SnapshotKind.Vss;

    public async Task<SnapshotLease> CreateAsync(SnapshotRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        if (!SnapshotName.IsMatch(request.Name)) throw new ArgumentException("Snapshot name must be a simple unique identifier.", nameof(request));
        if (!VolumeRoot.IsMatch(request.Source)) throw new ArgumentException("VSS source must be a volume root.", nameof(request));
        if (!Path.IsPathFullyQualified(request.SnapshotDirectory)) throw new ArgumentException("Snapshot directory must be absolute.", nameof(request));

        var session = new Session(request.Source.Replace('/', '\\'), Path.Combine(request.SnapshotDirectory, LedgerDirectory));
        using var cancellation = cancellationToken.Register(session.Cancel);
        var path = await session.StartAsync().ConfigureAwait(false);
        SnapshotLease? lease = null;
        lease = new SnapshotLease(path, () => session.ReleaseAsync(lease!.Succeeded));
        if (!cancellationToken.IsCancellationRequested) return lease;
        await lease.DisposeAsync().ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        return lease;
    }

    public Task<int> SweepLeftoversAsync(string snapshotDirectory, CancellationToken cancellationToken)
    {
        if (!Path.IsPathFullyQualified(snapshotDirectory)) throw new ArgumentException("Snapshot directory must be absolute.", nameof(snapshotDirectory));
        var ledger = Path.Combine(snapshotDirectory, LedgerDirectory);
        if (!Directory.Exists(ledger)) return Task.FromResult(0);
        ProtectedLedger.Verify(ledger);
        return OnComThread(() =>
        {
            var removed = 0;
            var failures = new List<Exception>();
            foreach (var entry in Directory.EnumerateFiles(ledger, "*" + LedgerExtension))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!Guid.TryParseExact(Path.GetFileNameWithoutExtension(entry), "N", out var id) || Live.ContainsKey(id)) continue;
                if ((File.GetAttributes(entry) & FileAttributes.ReparsePoint) != 0 || !ProtectedLedger.IsEntry(entry)) continue;
                try
                {
                    using var requester = Requester.Open(VssNative.ContextAll);
                    if (requester.Delete(id)) removed++;
                    File.Delete(entry);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                { failures.Add(new IOException("A leftover VSS snapshot could not be removed.", exception)); }
            }
            if (failures.Count > 0) throw new AggregateException(failures);
            return removed;
        });
    }

    private static Task<T> OnComThread<T>(Func<T> work)
    {
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        new Thread(() =>
        {
            var apartment = VssNative.CoInitializeEx(IntPtr.Zero, 0 ) >= 0;
            try { _ = ProcessSecurity.Value; done.SetResult(work()); }
            catch (Exception exception) { done.SetException(exception); }
            finally { if (apartment) VssNative.CoUninitialize(); }
        }) { IsBackground = true, Name = "vss-sweep" }.Start();
        return done.Task;
    }

    private sealed class Requester : IDisposable
    {
        private readonly IVssBackupComponents components;
        private Requester(IVssBackupComponents components) => this.components = components;
        public IVssBackupComponents Components => components;

        public static Requester Open(int context)
        {
            IVssBackupComponents components;
            try
            {
                Check(VssNative.CreateVssBackupComponents(out var raw), "create requester");
                try { components = (IVssBackupComponents)Marshal.GetObjectForIUnknown(raw); }
                finally { Marshal.Release(raw); }
            }
            catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException or InvalidCastException)
            { throw new SnapshotException(SnapshotFailureKind.Failed, "The VSS requester is not available on this system.", exception); }
            try
            {
                Check(components.InitializeForBackup(null), "initialize");
                Check(components.SetContext(context), "set context");
                Check(components.SetBackupState(false, false, VssNative.BackupTypeCopy, false), "set backup state");
                return new Requester(components);
            }
            catch { Marshal.FinalReleaseComObject(components); throw; }
        }

        public void Complete()
        {
            try
            {
                if (components.BackupComplete(out var async) < 0) return;
                try
                {
                    var deadline = DateTime.UtcNow.AddSeconds(30);
                    while (DateTime.UtcNow < deadline && async.QueryStatus(out var status, out _) >= 0 && status == VssNative.AsyncPending) _ = async.Wait(250);
                }
                finally { Marshal.FinalReleaseComObject(async); }
            }
            catch (COMException) { }
        }

        public void Abort() { try { _ = components.AbortBackup(); } catch (COMException) { } }

        public bool Delete(Guid snapshot)
        {
            var result = components.DeleteSnapshots(snapshot, VssNative.ObjectSnapshot, true, out var deleted, out _);
            if (result == VssNative.ObjectNotFound) return false;
            Check(result, "delete snapshot");
            return deleted > 0;
        }

        public void Dispose() => Marshal.FinalReleaseComObject(components);
    }

    private sealed class Session(string volume, string ledger)
    {
        private readonly TaskCompletionSource<string> created = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource finished = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly ManualResetEventSlim release = new();
        private volatile bool cancelled;
        private volatile bool succeeded;

        public void Cancel() => cancelled = true;

        public Task<string> StartAsync()
        {
            new Thread(Run) { IsBackground = true, Name = "vss-snapshot" }.Start();
            return created.Task;
        }

        public Task ReleaseAsync(bool succeeded)
        {
            this.succeeded = succeeded;
            release.Set();
            return finished.Task;
        }

        private void Run()
        {
            Requester? requester = null;
            Guid snapshot = default;
            string? entry = null;
            Exception? cleanupFailure = null;
            var failed = false;
            var apartment = VssNative.CoInitializeEx(IntPtr.Zero, 0 ) >= 0;
            try
            {
                _ = ProcessSecurity.Value;
                requester = Requester.Open(VssNative.ContextBackup);
                var path = Create(requester.Components, id =>
                {
                    snapshot = id;
                    Live[id] = 0;
                    ProtectedLedger.Ensure(ledger);
                    entry = Path.Combine(ledger, id.ToString("N") + LedgerExtension);
                    File.WriteAllText(entry, ProtectedLedger.Marker + "\n" + DateTimeOffset.UtcNow.ToString("O"));
                });
                created.SetResult(path);
                release.Wait();
            }
            catch (Exception exception) { failed = true; created.TrySetException(exception); }
            finally
            {
                if (requester is not null)
                {
                    try { if (failed || !succeeded) requester.Abort(); else requester.Complete(); if (snapshot != default) requester.Delete(snapshot); if (entry is not null) File.Delete(entry); }
                    catch (Exception exception) { cleanupFailure = exception; }
                    finally { requester.Dispose(); }
                }
                else if (entry is not null) { try { File.Delete(entry); } catch (IOException) { } }
                if (snapshot != default && cleanupFailure is null) Live.TryRemove(snapshot, out _);
                if (apartment) VssNative.CoUninitialize();
                if (cleanupFailure is null) finished.SetResult(); else finished.SetException(cleanupFailure);
            }
        }

        private string Create(IVssBackupComponents components, Action<Guid> owned)
        {
            Check(components.GatherWriterMetadata(out var gather), "gather writers"); Await(gather, "gather writers");
            Check(components.StartSnapshotSet(out _), "start set");
            Check(components.AddToSnapshotSet(volume, Guid.Empty, out var snapshot), "add volume");
            owned(snapshot);
            Check(components.PrepareForBackup(out var prepare), "prepare"); Await(prepare, "prepare");
            Check(components.DoSnapshotSet(out var take), "take snapshot"); Await(take, "take snapshot");
            Check(components.GetSnapshotProperties(snapshot, out var properties), "read snapshot");
            try
            {
                var device = Marshal.PtrToStringUni(properties.SnapshotDeviceObject);
                const string globalRootDevice = @"\\?\GLOBALROOT\Device\";
                if (device is null || !device.StartsWith(globalRootDevice, StringComparison.OrdinalIgnoreCase))
                    throw new SnapshotException(SnapshotFailureKind.Failed, "VSS returned no snapshot device.");
                return @"\\?\" + device[globalRootDevice.Length..] + "\\";
            }
            finally { VssNative.FreeSnapshotProperties(ref properties); }
        }

        private void Await(IVssAsync async, string operation)
        {
            try
            {
                while (true)
                {
                    _ = async.Wait(250);
                    Check(async.QueryStatus(out var status, out _), operation);
                    if (status != VssNative.AsyncPending)
                    {
                        if (status != VssNative.AsyncFinished) throw VssResult.ToException(status, operation);
                        return;
                    }
                    if (cancelled) { _ = async.Cancel(); throw new OperationCanceledException(); }
                }
            }
            finally { Marshal.FinalReleaseComObject(async); }
        }
    }

    private static void Check(int result, string operation)
    {
        if (result < 0) throw VssResult.ToException(result, operation);
    }
}
