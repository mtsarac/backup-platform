#Requires -RunAsAdministrator
[CmdletBinding()]
param(
    [Alias('PurgeIdentity')] [switch] $RemoveIdentity,
    [string] $StoreDirectory,
    [string] $Instance
)

function Ensure-BackupAgentAccountRights {
    if ('BackupAgentAccountRights' -as [type]) { return }
    Add-Type -TypeDefinition @'
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
public static class BackupAgentAccountRights {
    [StructLayout(LayoutKind.Sequential)] struct U { public ushort Length, MaximumLength; public IntPtr Buffer; }
    [StructLayout(LayoutKind.Sequential)] struct O { public uint Length; public IntPtr RootDirectory, ObjectName; public uint Attributes; public IntPtr SecurityDescriptor, SecurityQualityOfService; }
    [DllImport("advapi32.dll")] static extern uint LsaOpenPolicy(ref U s, ref O a, uint access, out IntPtr policy);
    [DllImport("advapi32.dll")] static extern uint LsaClose(IntPtr policy);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)] static extern uint LsaAddAccountRights(IntPtr policy, IntPtr sid, U[] rights, uint count);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)] static extern uint LsaRemoveAccountRights(IntPtr policy, IntPtr sid, bool all, U[] rights, uint count);
    [DllImport("advapi32.dll")] static extern bool ConvertStringSidToSid(string sid, out IntPtr result);
    [DllImport("kernel32.dll")] static extern IntPtr LocalFree(IntPtr handle);
    public static void Set(string sidString, string right, bool revoke) {
        IntPtr sid;
        if (!ConvertStringSidToSid(sidString, out sid)) throw new Win32Exception(Marshal.GetLastWin32Error());
        IntPtr policy = IntPtr.Zero;
        IntPtr buffer = IntPtr.Zero;
        try {
            U system = new U();
            O attributes = new O();
            attributes.Length = (uint)Marshal.SizeOf(typeof(O));
            uint status = LsaOpenPolicy(ref system, ref attributes, 0x0811, out policy);
            if (status != 0) throw new Win32Exception((int)status);
            byte[] bytes = Encoding.Unicode.GetBytes(right);
            buffer = Marshal.AllocHGlobal(bytes.Length + 2);
            Marshal.Copy(bytes, 0, buffer, bytes.Length);
            Marshal.WriteInt16(buffer, bytes.Length, 0);
            U value = new U();
            value.Length = (ushort)bytes.Length;
            value.MaximumLength = (ushort)(bytes.Length + 2);
            value.Buffer = buffer;
            status = revoke ? LsaRemoveAccountRights(policy, sid, false, new U[] { value }, 1) : LsaAddAccountRights(policy, sid, new U[] { value }, 1);
            if (status != 0 && !(revoke && status == 0xC0000034u)) throw new Win32Exception((int)status);
        } finally {
            if (buffer != IntPtr.Zero) Marshal.FreeHGlobal(buffer);
            if (policy != IntPtr.Zero) LsaClose(policy);
            LocalFree(sid);
        }
    }
}
'@
}
function Revoke-BackupAgentRight([string] $Sid, [string] $Right) { Ensure-BackupAgentAccountRights; [BackupAgentAccountRights]::Set($Sid, $Right, $true) }
$ErrorActionPreference = 'Stop'
if ($Instance -and $Instance -cnotmatch '\A[a-z0-9][a-z0-9-]{0,15}\z') { throw 'Instance must be 1-16 lowercase letters, digits or hyphens and start with a letter or digit.' }
$suffix = if ($Instance) { "-$Instance" } else { '' }
$ServiceName = "BackupAgent$suffix"
$UpdateTask = "BackupAgentUpdate$suffix"
if (-not $StoreDirectory) {
    $environment = (Get-ItemProperty -Path "HKLM:\SYSTEM\CurrentControlSet\Services\$ServiceName" -Name Environment -ErrorAction SilentlyContinue).Environment
    $setting = @($environment | Where-Object { $_ -like 'Agent__CredentialStoreDirectory=*' }) | Select-Object -First 1
    $StoreDirectory = if ($setting) { $setting.Substring('Agent__CredentialStoreDirectory='.Length) } else { Join-Path ([Environment]::GetFolderPath('CommonApplicationData')) $ServiceName }
}

function Assert-PurgeStore([string] $Path) {
    if (-not [IO.Path]::IsPathRooted($Path) -or $Path.StartsWith('\\')) { throw 'Identity purge requires an absolute local directory.' }
    $full = [IO.Path]::GetFullPath($Path).TrimEnd('\')
    $forbidden = @([IO.Path]::GetPathRoot($full).TrimEnd('\'), $env:WINDIR, $env:ProgramFiles, ${env:ProgramFiles(x86)}, [Environment]::GetFolderPath('CommonApplicationData'), $env:USERPROFILE)
    if ($forbidden -contains $full) { throw 'Refusing to purge a system, root or profile directory.' }
    for ($current = $full; $current; $current = [IO.Path]::GetDirectoryName($current)) {
        if ((Test-Path -LiteralPath $current) -and ((Get-Item -LiteralPath $current -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'Refusing identity purge through a reparse point.' }
    }
    if (Test-Path -LiteralPath $full) {
        if (-not (Test-Path -LiteralPath $full -PathType Container)) { throw 'Identity store must be a directory.' }
        foreach ($item in Get-ChildItem -LiteralPath $full -Force) {
            if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Refusing identity purge containing a reparse point.' }
            $owned = if ($item.PSIsContainer) { $item.Name -eq 'logs' }
                else { $item.Name -in 'agent-identity.bin', '.enrollment.lock', 'client-certificate.pfx', 'client-certificate.pass' -or $item.Name -match '^\.agent-identity\.bin\.[a-fA-F0-9]{32}\.tmp$' -or $item.Name -match '^client-certificate\.(pfx|pass)\.[a-fA-F0-9]{32}$' }
            if (-not $owned) {
                throw 'Refusing identity purge: this directory contains data not owned by the agent credential store.'
            }
            if ($item.PSIsContainer -and @(Get-ChildItem -LiteralPath $item.FullName -Recurse -Force | Where-Object { $_.Attributes -band [IO.FileAttributes]::ReparsePoint }).Count) { throw 'Refusing identity purge containing a reparse point.' }
        }
    }
    return $full
}

function Assert-PurgeInstall {
    $full = [IO.Path]::GetFullPath((Join-Path ([Environment]::GetFolderPath('ProgramFiles')) $ServiceName))
    for ($current = $full; $current; $current = [IO.Path]::GetDirectoryName($current)) {
        if ((Test-Path -LiteralPath $current) -and ((Get-Item -LiteralPath $current -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'Refusing installation removal through a reparse point.' }
    }
    if (Test-Path -LiteralPath $full) {
        if (-not (Test-Path -LiteralPath $full -PathType Container)) { throw 'The installation path is not a directory; nothing was removed.' }
        if (@(Get-ChildItem -LiteralPath $full -Recurse -Force | Where-Object { $_.Attributes -band [IO.FileAttributes]::ReparsePoint }).Count) { throw 'The installation contains reparse points; nothing was removed.' }
    }
    return $full
}

if ($RemoveIdentity) {
    $StoreDirectory = Assert-PurgeStore $StoreDirectory
    $InstallDirectory = Assert-PurgeInstall
}
if (Get-ScheduledTask -TaskName $UpdateTask -ErrorAction SilentlyContinue) {
    Stop-ScheduledTask -TaskName $UpdateTask -ErrorAction SilentlyContinue
    Unregister-ScheduledTask -TaskName $UpdateTask -Confirm:$false
}
$service = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
if ($service) {
    $marker = (Get-ItemProperty -Path "HKLM:\SYSTEM\CurrentControlSet\Services\$ServiceName" -Name BackupOperatorsAddedByInstaller -ErrorAction SilentlyContinue).BackupOperatorsAddedByInstaller
    if ($marker -eq 1) {
        $backupOperators = (New-Object Security.Principal.SecurityIdentifier 'S-1-5-32-551').Translate([Security.Principal.NTAccount]).Value.Split('\')[1]
        & net.exe localgroup $backupOperators "NT SERVICE\$ServiceName" /delete | Out-Null
        if ($LASTEXITCODE -ne 0) { Write-Warning 'The Backup Operators membership of the service account was already gone or could not be removed; check the group.' }
    }
    if ($service.Status -ne 'Stopped') {
        Stop-Service -Name $ServiceName -Force
        $service.WaitForStatus('Stopped', [TimeSpan]::FromSeconds(60))
    }
    $service.Dispose()
    & sc.exe delete $ServiceName | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'Windows Service removal failed.' }
    try { Revoke-BackupAgentRight ((New-Object Security.Principal.NTAccount "NT SERVICE\$ServiceName").Translate([Security.Principal.SecurityIdentifier]).Value) 'SeBackupPrivilege' }
    catch { Write-Warning "The SeBackupPrivilege right of NT SERVICE\$ServiceName could not be removed; check local security policy." }
}
if ([Diagnostics.EventLog]::SourceExists($ServiceName)) { Remove-EventLog -Source $ServiceName }
if ($RemoveIdentity) {
    $StoreDirectory = Assert-PurgeStore $StoreDirectory
    if (Test-Path -LiteralPath $StoreDirectory) { Remove-Item -LiteralPath $StoreDirectory -Recurse -Force }
    $updateStage = "$StoreDirectory.updates"
    if (Test-Path -LiteralPath $updateStage -PathType Container) {
        if (@(Get-ChildItem -LiteralPath $updateStage -Recurse -Force | Where-Object { $_.Attributes -band [IO.FileAttributes]::ReparsePoint }).Count) { throw 'Refusing removal of the update staging directory: it contains a reparse point.' }
        Remove-Item -LiteralPath $updateStage -Recurse -Force
    }
    if (Test-Path -LiteralPath $InstallDirectory) {
        $here = (Get-Location).ProviderPath
        if ($here.Equals($InstallDirectory, [StringComparison]::OrdinalIgnoreCase) -or $here.StartsWith($InstallDirectory + '\', [StringComparison]::OrdinalIgnoreCase)) { Set-Location -LiteralPath ([IO.Path]::GetDirectoryName($InstallDirectory)) }
        Remove-Item -LiteralPath $InstallDirectory -Recurse -Force
    }
    Write-Host "$ServiceName removed. Identity explicitly purged; a new enrollment token is required."
}
else {
    Write-Host "$ServiceName removed. Identity and saved backend address preserved for reinstall. Use -RemoveIdentity (alias -PurgeIdentity) only to explicitly erase enrollment."
}
