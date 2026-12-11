using System.Runtime.InteropServices;

namespace BackupPlatform.Agent.Platform.Windows.Vss;


[ComImport, Guid("507C37B4-CF5B-4e95-B0AF-14EB9767467E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IVssAsync
{
    [PreserveSig] int Cancel();
    [PreserveSig] int Wait(uint milliseconds);
    [PreserveSig] int QueryStatus(out int hresult, out int reserved);
}

[StructLayout(LayoutKind.Sequential)]
internal struct VssSnapshotProp
{
    public Guid SnapshotId;
    public Guid SnapshotSetId;
    public int SnapshotsCount;
    public IntPtr SnapshotDeviceObject;
    public IntPtr OriginalVolumeName;
    public IntPtr OriginatingMachine;
    public IntPtr ServiceMachine;
    public IntPtr ExposedName;
    public IntPtr ExposedPath;
    public Guid ProviderId;
    public int SnapshotAttributes;
    public long CreationTimestamp;
    public int Status;
}

[ComImport, Guid("665c1d5f-c218-414d-a05d-7fef5f9d5c86"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IVssBackupComponents
{
    [PreserveSig] int GetWriterComponentsCount();
    [PreserveSig] int GetWriterComponents();
    [PreserveSig] int InitializeForBackup([MarshalAs(UnmanagedType.BStr)] string? xml);
    [PreserveSig] int SetBackupState([MarshalAs(UnmanagedType.Bool)] bool selectComponents, [MarshalAs(UnmanagedType.Bool)] bool backupBootableSystemState, int backupType, [MarshalAs(UnmanagedType.Bool)] bool partialFileSupport);
    [PreserveSig] int InitializeForRestore();
    [PreserveSig] int SetRestoreState();
    [PreserveSig] int GatherWriterMetadata(out IVssAsync async);
    [PreserveSig] int GetWriterMetadataCount();
    [PreserveSig] int GetWriterMetadata();
    [PreserveSig] int FreeWriterMetadata();
    [PreserveSig] int AddComponent();
    [PreserveSig] int PrepareForBackup(out IVssAsync async);
    [PreserveSig] int AbortBackup();
    [PreserveSig] int GatherWriterStatus();
    [PreserveSig] int GetWriterStatusCount();
    [PreserveSig] int FreeWriterStatus();
    [PreserveSig] int GetWriterStatus();
    [PreserveSig] int SetBackupSucceeded();
    [PreserveSig] int SetBackupOptions();
    [PreserveSig] int SetSelectedForRestore();
    [PreserveSig] int SetRestoreOptions();
    [PreserveSig] int SetAdditionalRestores();
    [PreserveSig] int SetPreviousBackupStamp();
    [PreserveSig] int SaveAsXML();
    [PreserveSig] int BackupComplete(out IVssAsync async);
    [PreserveSig] int AddAlternativeLocationMapping();
    [PreserveSig] int AddRestoreSubcomponent();
    [PreserveSig] int SetFileRestoreStatus();
    [PreserveSig] int AddNewTarget();
    [PreserveSig] int SetRangesFilePath();
    [PreserveSig] int PreRestore();
    [PreserveSig] int PostRestore();
    [PreserveSig] int SetContext(int context);
    [PreserveSig] int StartSnapshotSet(out Guid snapshotSetId);
    [PreserveSig] int AddToSnapshotSet([MarshalAs(UnmanagedType.LPWStr)] string volumeName, Guid providerId, out Guid snapshotId);
    [PreserveSig] int DoSnapshotSet(out IVssAsync async);
    [PreserveSig] int DeleteSnapshots(Guid sourceObjectId, int sourceObjectType, [MarshalAs(UnmanagedType.Bool)] bool forceDelete, out int deletedSnapshots, out Guid nonDeletedSnapshotId);
    [PreserveSig] int ImportSnapshots();
    [PreserveSig] int BreakSnapshotSet();
    [PreserveSig] int GetSnapshotProperties(Guid snapshotId, out VssSnapshotProp properties);
}

internal static class VssNative
{
    public const int AsyncFinished = 0x0004230A;
    public const int AsyncPending = 0x00042309;
    public const int ContextBackup = 0;
    public const int BackupTypeCopy = 5;
    public const int ContextAll = unchecked((int)0xFFFFFFFF);
    public const int ObjectSnapshot = 3;
    public const int ObjectNotFound = unchecked((int)0x80042308);

    [DllImport("vssapi.dll", EntryPoint = "?CreateVssBackupComponents@@YAJPEAPEAVIVssBackupComponents@@@Z")]
    public static extern int CreateVssBackupComponents(out IntPtr components);

    [DllImport("vssapi.dll", EntryPoint = "VssFreeSnapshotPropertiesInternal")]
    public static extern void FreeSnapshotProperties(ref VssSnapshotProp properties);

    [DllImport("ole32.dll")]
    public static extern int CoInitializeEx(IntPtr reserved, int flags);

    [DllImport("ole32.dll")]
    public static extern void CoUninitialize();

    [DllImport("ole32.dll")]
    public static extern int CoInitializeSecurity(IntPtr descriptor, int authServices, IntPtr authServiceList, IntPtr reserved, int authLevel, int impersonation, IntPtr authInfo, int capabilities, IntPtr reserved3);
}
