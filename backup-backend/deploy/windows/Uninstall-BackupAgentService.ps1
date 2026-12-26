#Requires -RunAsAdministrator
[CmdletBinding()]
param(
    [Alias('PurgeIdentity')] [switch] $RemoveIdentity,
    [string] $StoreDirectory,
    [string] $Instance
)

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
if (-not ('BackupAgentAccountRightsRevoke' -as [type])) {
    Add-Type -TypeDefinition @'
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

public static class BackupAgentAccountRightsRevoke
{
    [StructLayout(LayoutKind.Sequential)]
    private struct LsaUnicodeString { public ushort Length; public ushort MaximumLength; public IntPtr Buffer; }
    [StructLayout(LayoutKind.Sequential)]
    private struct LsaObjectAttributes { public uint Length; public IntPtr RootDirectory; public IntPtr ObjectName; public uint Attributes; public IntPtr SecurityDescriptor; public IntPtr SecurityQualityOfService; }

    [DllImport("advapi32.dll")] private static extern uint LsaOpenPolicy(ref LsaUnicodeString systemName, ref LsaObjectAttributes attributes, uint desiredAccess, out IntPtr policy);
    [DllImport("advapi32.dll")] private static extern uint LsaClose(IntPtr policy);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)] private static extern uint LsaRemoveAccountRights(IntPtr policy, IntPtr sid, bool allRights, LsaUnicodeString[] rights, uint count);
    [DllImport("advapi32.dll")] private static extern bool ConvertStringSidToSid(string sid, out IntPtr result);
    [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr handle);

    public static void Revoke(string sidString, string right)
    {
        IntPtr sid;
        if (!ConvertStringSidToSid(sidString, out sid)) return;
        var system = new LsaUnicodeString();
        var attributes = new LsaObjectAttributes();
        IntPtr policy;
        uint status = LsaOpenPolicy(ref system, ref attributes, 0x0811, out policy);
        if (status != 0) { LocalFree(sid); throw new Win32Exception((int)status, "LsaOpenPolicy failed."); }
        var bytes = Encoding.Unicode.GetBytes(right);
        var buffer = Marshal.AllocHGlobal(bytes.Length + 2);
        Marshal.Copy(bytes, 0, buffer, bytes.Length);
        Marshal.WriteInt16(buffer, bytes.Length, 0);
        var value = new LsaUnicodeString { Length = (ushort)bytes.Length, MaximumLength = (ushort)(bytes.Length + 2), Buffer = buffer };
        try
        {
            status = LsaRemoveAccountRights(policy, sid, false, new[] { value }, 1);
            if (status != 0 && status != 0xC0000034) throw new Win32Exception((int)status, "LsaRemoveAccountRights failed.");
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
            LsaClose(policy);
            LocalFree(sid);
        }
    }
}
'@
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
    $account = "NT SERVICE\$ServiceName"
    try {
        $sid = (New-Object Security.Principal.NTAccount $account).Translate([Security.Principal.SecurityIdentifier])
        [BackupAgentAccountRightsRevoke]::Revoke($sid.Value, 'SeBackupPrivilege')
    }
    catch { Write-Warning "The SeBackupPrivilege right of $account could not be removed; check local security policy." }
    & sc.exe delete $ServiceName | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'Windows Service removal failed.' }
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
