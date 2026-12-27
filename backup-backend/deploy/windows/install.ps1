
[CmdletBinding()]
param(
    [string] $Server,
    [string] $Token,
    [string] $AgentName,
    [string] $BinaryDirectory,
    [string] $BackendUri,
    [string] $EnrollmentToken,
    [string] $StoreDirectory,
    [hashtable] $TrustedUpdateKeys = @{},
    [switch] $EnableVss,
    [string] $DataDirectory,
    [switch] $Interactive,
    [switch] $NonInteractive,
    [switch] $ReplaceExisting,
    [switch] $NoPrompt,
    [ValidateSet('tr', 'en')] [string] $Language = 'en',
    [string] $Sha256,
    [string] $Instance,
    [string[]] $FileRoots = @(),
    [string[]] $WriteRoots = @()
)
$ErrorActionPreference = 'Stop'
function Text([string] $English, [string] $Turkish) {
    if ($Language -eq 'tr') { return $Turkish }
    return $English
}
function Fail([string] $English, [string] $Turkish) { throw (Text $English $Turkish) }
if (-not ('BackupAgentAccountRights' -as [type])) {
    Add-Type -TypeDefinition @'
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

public static class BackupAgentAccountRights
{
    [StructLayout(LayoutKind.Sequential)]
    private struct LsaUnicodeString
    {
        public ushort Length;
        public ushort MaximumLength;
        public IntPtr Buffer;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LsaObjectAttributes
    {
        public uint Length;
        public IntPtr RootDirectory;
        public IntPtr ObjectName;
        public uint Attributes;
        public IntPtr SecurityDescriptor;
        public IntPtr SecurityQualityOfService;
    }

    [DllImport("advapi32.dll")]
    private static extern uint LsaOpenPolicy(ref LsaUnicodeString systemName, ref LsaObjectAttributes attributes, uint desiredAccess, out IntPtr policy);

    [DllImport("advapi32.dll")]
    private static extern uint LsaClose(IntPtr policy);

    [DllImport("advapi32.dll")]
    private static extern uint LsaFreeMemory(IntPtr buffer);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    private static extern uint LsaAddAccountRights(IntPtr policy, IntPtr sid, LsaUnicodeString[] rights, uint count);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    private static extern uint LsaRemoveAccountRights(IntPtr policy, IntPtr sid, bool allRights, LsaUnicodeString[] rights, uint count);

    [DllImport("advapi32.dll")]
    private static extern bool ConvertStringSidToSid(string sid, out IntPtr result);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr handle);

    private const uint PolicyRights = 0x0811;

    private static IntPtr OpenPolicy()
    {
        var system = new LsaUnicodeString();
        var attributes = new LsaObjectAttributes();
        IntPtr policy;
        uint status = LsaOpenPolicy(ref system, ref attributes, PolicyRights, out policy);
        if (status != 0) throw new Win32Exception((int)status, "LsaOpenPolicy failed.");
        return policy;
    }

    private static LsaUnicodeString ToUnicodeString(string value)
    {
        var bytes = Encoding.Unicode.GetBytes(value);
        var buffer = Marshal.AllocHGlobal(bytes.Length + 2);
        Marshal.Copy(bytes, 0, buffer, bytes.Length);
        Marshal.WriteInt16(buffer, bytes.Length, 0);
        return new LsaUnicodeString { Length = (ushort)bytes.Length, MaximumLength = (ushort)(bytes.Length + 2), Buffer = buffer };
    }

    private static void Release(LsaUnicodeString value)
    {
        if (value.Buffer != IntPtr.Zero) Marshal.FreeHGlobal(value.Buffer);
    }

    public static void Grant(string sidString, string right)
    {
        IntPtr sid;
        if (!ConvertStringSidToSid(sidString, out sid)) throw new Win32Exception(Marshal.GetLastWin32Error(), "ConvertStringSidToSid failed.");
        var policy = OpenPolicy();
        var rightValue = ToUnicodeString(right);
        try
        {
            uint status = LsaAddAccountRights(policy, sid, new[] { rightValue }, 1);
            if (status != 0) throw new Win32Exception((int)status, "LsaAddAccountRights failed.");
        }
        finally
        {
            Release(rightValue);
            LsaClose(policy);
            LocalFree(sid);
        }
    }

    public static void Revoke(string sidString, string right)
    {
        IntPtr sid;
        if (!ConvertStringSidToSid(sidString, out sid)) return;
        var policy = OpenPolicy();
        var rightValue = ToUnicodeString(right);
        try
        {
            uint status = LsaRemoveAccountRights(policy, sid, false, new[] { rightValue }, 1);
            if (status != 0 && status != 0xC0000034) throw new Win32Exception((int)status, "LsaRemoveAccountRights failed.");
        }
        finally
        {
            Release(rightValue);
            LsaClose(policy);
            LocalFree(sid);
        }
    }
}
'@
}
function Assert-SafePath([string] $Path) {
    $full = [IO.Path]::GetFullPath($Path)
    if (-not [IO.Path]::IsPathRooted($Path) -or $full.StartsWith('\\')) { Fail 'Use an absolute local installation path.' 'Mutlak ve yerel bir kurulum yolu kullanin.' }
    for ($current = $full; $current; $current = [IO.Path]::GetDirectoryName($current)) {
        if ((Test-Path -LiteralPath $current) -and ((Get-Item -LiteralPath $current -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            Fail 'Installation paths must not contain reparse points.' 'Kurulum yollari yeniden ayristirma noktasi icermemelidir.'
        }
    }
    return $full
}
function Assert-WriteRoot([string] $Path) {
    $full = (Assert-SafePath $Path).TrimEnd('\')
    $drive = [IO.Path]::GetPathRoot($full).TrimEnd('\')
    if ($full.Equals($drive, [StringComparison]::OrdinalIgnoreCase)) {
        Fail 'Use a specific folder for -WriteRoots, not a drive root.' '-WriteRoots icin bir disk koku degil, belirli bir klasor verin.'
    }
    $bases = @([Environment]::GetFolderPath('ProgramFiles'), [Environment]::GetFolderPath('CommonApplicationData'))
    $agentFolders = foreach ($base in $bases) {
        if ($base -and (Test-Path -LiteralPath $base -PathType Container)) {
            Get-ChildItem -LiteralPath $base -Directory -Force -ErrorAction SilentlyContinue |
                Where-Object { $_.Name -like 'BackupAgent*' } | ForEach-Object { $_.FullName.TrimEnd('\') }
        }
    }
    $forbidden = @(
        $env:WINDIR, $env:ProgramFiles, ${env:ProgramFiles(x86)}, [Environment]::GetFolderPath('CommonApplicationData')
    ) + @($agentFolders) | Where-Object { $_ } | ForEach-Object { [IO.Path]::GetFullPath($_).TrimEnd('\') } | Select-Object -Unique
    foreach ($prefix in $forbidden) {
        if ($full.Equals($prefix, [StringComparison]::OrdinalIgnoreCase) -or
            $full.StartsWith($prefix + '\', [StringComparison]::OrdinalIgnoreCase)) {
            Fail 'Use a specific folder for -WriteRoots outside system trees and agent folders.' '-WriteRoots icin sistem agaclari ve ajan klasorleri disinda belirli bir klasor verin.'
        }
    }
    if (-not (Test-Path -LiteralPath $full -PathType Container)) { Fail 'Every -WriteRoots value must be an existing directory.' '-WriteRoots degerlerinin her biri var olan bir dizin olmalidir.' }
    return $full
}
function New-ProtectedDirectory([string] $Path) {
    $security = New-Object Security.AccessControl.DirectorySecurity
    $administrators = New-Object Security.Principal.SecurityIdentifier 'S-1-5-32-544'
    $security.SetOwner($administrators)
    $security.SetAccessRuleProtection($true, $false)
    foreach ($sid in @($administrators, (New-Object Security.Principal.SecurityIdentifier 'S-1-5-18'))) {
        $security.AddAccessRule((New-Object Security.AccessControl.FileSystemAccessRule($sid, 'FullControl', 'ContainerInherit,ObjectInherit', 'None', 'Allow')))
    }
    $null = [IO.Directory]::CreateDirectory($Path)
    Set-Acl -Path $Path -AclObject $security
}
function Merge-ServiceEnvironment([string[]] $Existing, [string[]] $Managed) {
    $names = @($Managed | ForEach-Object { $_.Split('=')[0] })
    @($Existing | Where-Object { $_ -and ($names -inotcontains $_.Split('=')[0]) }) + $Managed
}
function Read-PackagedUpdateKeys([string] $Path) {
    $keys = @{}
    if (Test-Path -LiteralPath $Path -PathType Leaf) {
        $saved = Get-Content -LiteralPath $Path -Raw | ConvertFrom-Json
        foreach ($key in $saved.PSObject.Properties) {
            if ($key.Name -cnotmatch '^[A-Za-z0-9._-]{1,64}$' -or $key.Value -isnot [string] -or $key.Value -notmatch '^\s*-----BEGIN PUBLIC KEY-----') { throw 'Invalid packaged update trust.' }
            $keys[$key.Name] = $key.Value
        }
    }
    return $keys
}
function Select-UpdateKeys([hashtable] $Explicit, [hashtable] $Saved, [hashtable] $Packaged) {
    if ($Explicit.Count -gt 0) { return $Explicit }
    if ($Saved.Count -gt 0) { return $Saved }
    return $Packaged
}
$PackagedUpdateKeys = if ($PSScriptRoot) { Read-PackagedUpdateKeys (Join-Path $PSScriptRoot 'trusted-update-keys.json') } else { @{} }
function Get-PackageChecksum([string] $List, [string] $FileName) {
    $hits = @(($List -split "`n") | ForEach-Object { $_.TrimEnd("`r") } | Where-Object { $_ -cmatch '^[0-9a-f]{64}  \S+$' -and $_.Substring(66) -ceq $FileName })
    if ($hits.Count -eq 1) { return $hits[0].Substring(0, 64) }
    return ''
}
function Get-ServiceState {
    $cim = Get-CimInstance Win32_Service -Filter "Name='$ServiceName'"
    @{ Path = $cim.PathName; StartMode = $cim.StartMode; Running = ($cim.State -eq 'Running')
       Environment = @((Get-ItemProperty -Path "HKLM:\SYSTEM\CurrentControlSet\Services\$ServiceName" -Name Environment -ErrorAction SilentlyContinue).Environment | Where-Object { $_ }) }
}
function Restore-ServiceState($State) {
    if ($State.Environment.Count) { Set-ItemProperty -Path "HKLM:\SYSTEM\CurrentControlSet\Services\$ServiceName" -Name Environment -Type MultiString -Value $State.Environment }
    $service = Get-CimInstance Win32_Service -Filter "Name='$ServiceName'"
    $null = Invoke-CimMethod -InputObject $service -MethodName Change -Arguments @{ PathName = $State.Path }
    $mode = switch ($State.StartMode) { 'Manual' { 'demand' } 'Disabled' { 'disabled' } default { 'delayed-auto' } }
    & sc.exe config $ServiceName start= $mode | Out-Null
}
function Start-PreviousService($State) { if ($State -and $State.Running) { Start-Service -Name $ServiceName } }
function Get-AgentNames([string] $Instance, [string] $ProgramFiles, [string] $ProgramData) {
    if ($Instance -and $Instance -cnotmatch '\A[a-z0-9][a-z0-9-]{0,15}\z') { Fail 'Instance must be 1-16 lowercase letters, digits or hyphens and start with a letter or digit.' 'Ornek adi 1-16 kucuk harf, rakam veya tire olmali ve harf ya da rakamla baslamalidir.' }
    $suffix = if ($Instance) { "-$Instance" } else { '' }
    @{ Service = "BackupAgent$suffix"; Task = "BackupAgentUpdate$suffix"; Install = "$ProgramFiles\BackupAgent$suffix"; Store = "$ProgramData\BackupAgent$suffix"; Data = "$ProgramData\BackupAgentData$suffix" }
}
function Assert-PurgeStore([string] $Path) {
    $full = (Assert-SafePath $Path).TrimEnd('\')
    $forbidden = @([IO.Path]::GetPathRoot($full).TrimEnd('\'), $env:WINDIR, $env:ProgramFiles, ${env:ProgramFiles(x86)}, [Environment]::GetFolderPath('CommonApplicationData'), $env:USERPROFILE)
    if ($forbidden -contains $full) { Fail 'Refusing to remove a system, root or profile directory.' 'Sistem, kok veya profil dizini kaldirilmaz.' }
    if (Test-Path -LiteralPath $full) {
        if (-not (Test-Path -LiteralPath $full -PathType Container)) { Fail 'The identity store must be a directory.' 'Kimlik deposu bir dizin olmalidir.' }
        foreach ($item in Get-ChildItem -LiteralPath $full -Force) {
            if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { Fail 'Refusing removal through a reparse point.' 'Yeniden ayristirma noktasi uzerinden silme reddedildi.' }
            $owned = if ($item.PSIsContainer) { $item.Name -eq 'logs' }
                else { $item.Name -in 'agent-identity.bin', '.enrollment.lock', 'client-certificate.pfx', 'client-certificate.pass' -or $item.Name -match '^\.agent-identity\.bin\.[a-fA-F0-9]{32}\.tmp$' -or $item.Name -match '^client-certificate\.(pfx|pass)\.[a-fA-F0-9]{32}$' }
            if (-not $owned) {
                Fail 'Refusing removal: a directory contains data not owned by the agent credential store; nothing was removed.' 'Silme reddedildi: bir dizin ajan kimlik deposuna ait olmayan veri iceriyor; hicbir sey silinmedi.'
            }
        }
    }
    return $full
}
function Assert-PurgeUpdateStage([string] $Path) {
    $full = (Assert-SafePath $Path).TrimEnd('\')
    if (Test-Path -LiteralPath $full) {
        if (-not (Test-Path -LiteralPath $full -PathType Container)) { Fail 'The update staging path must be a directory; nothing was removed.' 'Guncelleme hazirlik yolu bir dizin olmalidir; hicbir sey silinmedi.' }
        if (@(Get-ChildItem -LiteralPath $full -Recurse -Force | Where-Object { $_.Attributes -band [IO.FileAttributes]::ReparsePoint }).Count) {
            Fail 'Refusing removal through a reparse point.' 'Yeniden ayristirma noktasi uzerinden silme reddedildi.'
        }
    }
    return $full
}
function Get-ServiceSetting([string] $Name) {
    $environment = (Get-ItemProperty -Path "HKLM:\SYSTEM\CurrentControlSet\Services\$ServiceName" -Name Environment -ErrorAction SilentlyContinue).Environment
    $setting = @($environment | Where-Object { $_ -like "$Name=*" }) | Select-Object -First 1
    if ($setting) { return $setting.Substring($Name.Length + 1) }
}
function Remove-ExistingAgent([string] $InstallPath, [string] $StorePath) {
    $stores = @($StorePath)
    $registered = Get-ServiceSetting 'Agent__CredentialStoreDirectory'
    if ($registered -and -not $registered.Equals($StorePath, [StringComparison]::OrdinalIgnoreCase)) { $stores += $registered }
    $stores = @($stores | ForEach-Object { Assert-PurgeStore $_ })
    $stages = @()
    foreach ($store in $stores) { $stages += Assert-PurgeUpdateStage "$store.updates" }
    if (Test-Path -LiteralPath $InstallPath) {
        if (-not (Test-Path -LiteralPath $InstallPath -PathType Container)) { Fail 'The installation path is not a directory; nothing was removed.' 'Kurulum yolu bir dizin degil; hicbir sey silinmedi.' }
        if (@(Get-ChildItem -LiteralPath $InstallPath -Recurse -Force | Where-Object { $_.Attributes -band [IO.FileAttributes]::ReparsePoint }).Count) {
            Fail 'The installation contains reparse points; nothing was removed.' 'Kurulum yeniden ayristirma noktasi iceriyor; hicbir sey silinmedi.'
        }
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
        }
        if ($service.Status -ne 'Stopped') { Stop-Service -Name $ServiceName -Force; $service.WaitForStatus('Stopped', [TimeSpan]::FromSeconds(60)) }
        $service.Dispose()
        & sc.exe delete $ServiceName | Out-Null
        if ($LASTEXITCODE -ne 0) { Fail 'Windows Service removal failed.' 'Windows hizmeti kaldirilamadi.' }
        try { [BackupAgentAccountRights]::Revoke((New-Object Security.Principal.NTAccount "NT SERVICE\$ServiceName").Translate([Security.Principal.SecurityIdentifier]).Value, 'SeBackupPrivilege') }
        catch { Write-Warning "The SeBackupPrivilege right of NT SERVICE\$ServiceName could not be removed; check local security policy." }
    }
    if ([Diagnostics.EventLog]::SourceExists($ServiceName)) { Remove-EventLog -Source $ServiceName }
    foreach ($store in $stores) { if (Test-Path -LiteralPath $store) { Remove-Item -LiteralPath $store -Recurse -Force } }
    foreach ($stage in $stages) { if (Test-Path -LiteralPath $stage) { Remove-Item -LiteralPath $stage -Recurse -Force } }
    if (Test-Path -LiteralPath $InstallPath) { Remove-Item -LiteralPath $InstallPath -Recurse -Force }
}
function Install-AgentService {
    param([string] $BinaryDirectory, [string] $BackendUri, [string] $EnrollmentToken, [string] $AgentName,
        [string] $StoreDirectory, [hashtable] $TrustedUpdateKeys, [hashtable] $PackagedUpdateKeys, [switch] $EnableVss, [string] $DataDirectory, [string[]] $WriteRoots = @())
    & {
        param($BinaryDirectory, $BackendUri, $EnrollmentToken, $AgentName, $StoreDirectory, $TrustedUpdateKeys, $PackagedUpdateKeys, $EnableVss, $DataDirectory, $WriteRoots)
$ErrorActionPreference = 'Stop'
$script:PreviousService = $null
$account = "NT SERVICE\$ServiceName"

function Set-ServiceExecutable([string] $Path) {
    $service = Get-CimInstance Win32_Service -Filter "Name='$ServiceName'"
    $result = Invoke-CimMethod -InputObject $service -MethodName Change -Arguments @{ PathName = $Path }
    if ($result.ReturnValue -ne 0) { throw 'Windows Service executable configuration failed.' }
}

function Assert-SafePath([string] $Path) {
    if (-not [IO.Path]::IsPathRooted($Path) -or $Path.StartsWith('\\')) { throw 'Use an absolute local path.' }
    $full = [IO.Path]::GetFullPath($Path).TrimEnd('\')
    if ($full -eq [IO.Path]::GetPathRoot($full).TrimEnd('\')) { throw 'The filesystem root is not an agent directory.' }
    for ($current = $full; $current; $current = [IO.Path]::GetDirectoryName($current)) {
        if ((Test-Path -LiteralPath $current) -and ((Get-Item -LiteralPath $current -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw 'Agent paths must not contain a reparse point.'
        }
    }
    return $full
}

function New-ProtectedDirectory([string] $Path, [Security.Principal.SecurityIdentifier] $ServiceSid) {
    $security = New-Object Security.AccessControl.DirectorySecurity
    $security.SetOwner((New-Object Security.Principal.SecurityIdentifier 'S-1-5-32-544'))
    $security.SetAccessRuleProtection($true, $false)
    foreach ($sid in @($ServiceSid, (New-Object Security.Principal.SecurityIdentifier 'S-1-5-18'), (New-Object Security.Principal.SecurityIdentifier 'S-1-5-32-544'))) {
        $rule = New-Object Security.AccessControl.FileSystemAccessRule($sid, 'FullControl', 'ContainerInherit,ObjectInherit', 'None', 'Allow')
        $security.AddAccessRule($rule)
    }
    $null = [IO.Directory]::CreateDirectory($Path)
    Set-Acl -Path $Path -AclObject $security
}
function Assert-OutsideBinaries([string] $Path) {
    if ($Path.Equals($binary, [StringComparison]::OrdinalIgnoreCase) -or
        $Path.StartsWith("$binary\", [StringComparison]::OrdinalIgnoreCase) -or
        $binary.StartsWith("$Path\", [StringComparison]::OrdinalIgnoreCase)) {
        throw 'Mutable identity/update staging paths must be separate from the protected binary tree.'
    }
}
function Get-SqlServerServiceSid {
    foreach ($service in @(Get-CimInstance Win32_Service | Where-Object { $_.PathName -match 'sqlservr\.exe' -and $_.StartName })) {
        try { (New-Object Security.Principal.NTAccount $service.StartName).Translate([Security.Principal.SecurityIdentifier]).Value } catch { }
    }
}
function Find-PostgreSqlTools {
    $bins = @(Get-ChildItem -Path (Join-Path $env:ProgramFiles 'PostgreSQL\*\bin') -Directory -ErrorAction SilentlyContinue |
        Where-Object { (Test-Path -LiteralPath (Join-Path $_.FullName 'pg_dump.exe')) -and (Test-Path -LiteralPath (Join-Path $_.FullName 'pg_restore.exe')) } |
        Sort-Object { (Split-Path (Split-Path $_.FullName) -Leaf) -as [int] } -Descending)
    if ($bins.Count -gt 0) { return $bins[0].FullName }
}

$binary = Assert-SafePath ([IO.Path]::GetFullPath($BinaryDirectory))
$store = Assert-SafePath $StoreDirectory
Assert-OutsideBinaries $store
$data = Assert-SafePath $DataDirectory
Assert-OutsideBinaries $data
$stagingDirectory = Join-Path $data 'staging'
foreach ($root in $FileRoots) {
    $null = Assert-SafePath $root
    if (-not (Test-Path -LiteralPath $root -PathType Container)) { throw 'Every Roots value must be an existing directory.' }
}
$validatedWriteRoots = @($WriteRoots | ForEach-Object { Assert-WriteRoot $_ } | Select-Object -Unique)
$executable = Join-Path $binary 'BackupPlatform.Agent.Host.exe'
if (-not (Test-Path -LiteralPath $executable -PathType Leaf)) { throw 'BackupPlatform.Agent.Host.exe was not found in BinaryDirectory.' }
$null = Assert-SafePath $executable
$activeFile = Join-Path $binary 'update-control\active.json'
$keepActive = $false
if (Test-Path -LiteralPath $activeFile -PathType Leaf) {
    $active = Get-Content -LiteralPath $activeFile -Raw | ConvertFrom-Json
    $activeVersion = $null
    $packagedVersion = [Version] [Diagnostics.FileVersionInfo]::GetVersionInfo($executable).ProductVersion.Split('+')[0]
    if ([Version]::TryParse($active.Version, [ref] $activeVersion) -and $activeVersion -ge $packagedVersion -and
        $active.Executable.StartsWith("$binary\", [StringComparison]::OrdinalIgnoreCase) -and (Test-Path -LiteralPath $active.Executable -PathType Leaf)) {
        $executable = $active.Executable
        $keepActive = $true
    }
}
$installerSid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
$trustedBinaryOwners = @('S-1-5-18', 'S-1-5-32-544', $installerSid)
$trustedBinaryOwners += (New-Object Security.Principal.NTAccount 'NT SERVICE\TrustedInstaller').Translate([Security.Principal.SecurityIdentifier]).Value
$writeRights = [Security.AccessControl.FileSystemRights]::Write -bor [Security.AccessControl.FileSystemRights]::Delete -bor [Security.AccessControl.FileSystemRights]::DeleteSubdirectoriesAndFiles -bor [Security.AccessControl.FileSystemRights]::ChangePermissions -bor [Security.AccessControl.FileSystemRights]::TakeOwnership
foreach ($item in @((Get-Item -LiteralPath $binary)) + @(Get-ChildItem -LiteralPath $binary -Recurse -Force)) {
    if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'The published binary tree must not contain reparse points.' }
    $acl = Get-Acl -LiteralPath $item.FullName
    if ($trustedBinaryOwners -notcontains $acl.GetOwner([Security.Principal.SecurityIdentifier]).Value) { throw 'The published binary tree has an untrusted owner. Publish under an administrator-controlled directory.' }
    foreach ($rule in $acl.GetAccessRules($true, $true, [Security.Principal.SecurityIdentifier])) {
        if ($rule.AccessControlType -eq 'Allow' -and ($rule.FileSystemRights -band $writeRights) -and $trustedBinaryOwners -notcontains $rule.IdentityReference.Value) {
            throw 'The published binary tree is writable by an untrusted account. Publish under an administrator-controlled directory.'
        }
    }
}
$replacementRights = [Security.AccessControl.FileSystemRights]::Delete -bor [Security.AccessControl.FileSystemRights]::DeleteSubdirectoriesAndFiles -bor [Security.AccessControl.FileSystemRights]::ChangePermissions -bor [Security.AccessControl.FileSystemRights]::TakeOwnership
for ($ancestor = [IO.Path]::GetDirectoryName($binary); $ancestor; $ancestor = [IO.Path]::GetDirectoryName($ancestor)) {
    $acl = Get-Acl -LiteralPath $ancestor
    if ($trustedBinaryOwners -notcontains $acl.GetOwner([Security.Principal.SecurityIdentifier]).Value) { throw 'The protected updater requires administrator-controlled ancestor directories.' }
    foreach ($rule in $acl.GetAccessRules($true, $true, [Security.Principal.SecurityIdentifier])) {
        if ($rule.AccessControlType -eq 'Allow' -and -not ($rule.PropagationFlags -band [Security.AccessControl.PropagationFlags]::InheritOnly) -and
            ($rule.FileSystemRights -band $replacementRights) -and $trustedBinaryOwners -notcontains $rule.IdentityReference.Value) {
            throw 'An untrusted account can replace an ancestor of the privileged updater. Install under Program Files.'
        }
    }
}
$savedSettingsPath = Join-Path $binary 'update-control\update-settings.json'
if ((Test-Path -LiteralPath $savedSettingsPath -PathType Leaf) -and [string] (Get-Content -LiteralPath $savedSettingsPath -Raw | ConvertFrom-Json).Instance -cne $Instance) {
    throw 'This binary directory belongs to another agent instance. Use a separate copy of the published agent for each instance.'
}
$existingService = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
$hasIdentity = Test-Path -LiteralPath (Join-Path $store 'agent-identity.bin')
if ($BackendUri -or -not $hasIdentity) {
    $uri = $null
    if (-not [Uri]::TryCreate($BackendUri, [UriKind]::Absolute, [ref]$uri) -or $uri.Scheme -ne 'https' -or -not $uri.Host -or $uri.UserInfo -or $uri.Query -or $uri.Fragment) {
        throw 'BackendUri must be an absolute HTTPS address without user information, query or fragment.'
    }
}
if (-not $hasIdentity) {
    if (-not $EnrollmentToken) {
        $secureToken = Read-Host 'Enrollment token (hidden)' -AsSecureString
        $pointer = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($secureToken)
        try { $EnrollmentToken = [Runtime.InteropServices.Marshal]::PtrToStringBSTR($pointer) }
        finally { [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($pointer); $secureToken.Dispose() }
    }
    if ($EnrollmentToken -notmatch '^[0-9a-fA-F]{32}\.[A-Za-z0-9_-]{43}$' -or $EnrollmentToken.StartsWith('00000000000000000000000000000000.')) {
        throw 'The enrollment token is malformed. Copy the complete token from the wizard.'
    }
}
if ($AgentName -and ($AgentName.Length -gt 255 -or $AgentName -match '[\x00-\x1F\x7F]' -or -not $AgentName.Trim())) { throw 'AgentName must contain 1-255 characters without control characters.' }

if (-not [Diagnostics.EventLog]::SourceExists($ServiceName)) { New-EventLog -LogName Application -Source $ServiceName }
if ($existingService) {
    $script:PreviousService = Get-ServiceState
    if ($existingService.Status -ne 'Stopped') { Stop-Service -Name $ServiceName -Force; $existingService.WaitForStatus('Stopped', [TimeSpan]::FromSeconds(60)) }
    $existingService.Dispose()
}
else {
    $creation = Invoke-CimMethod -ClassName Win32_Service -MethodName Create -Arguments @{
        Name = $ServiceName
        DisplayName = 'Backup Platform Agent'
        PathName = "`"$executable`""
        ServiceType = [byte] 16
        ErrorControl = [byte] 1
        StartMode = 'Manual'
        StartName = $account
    }
    if ($creation.ReturnValue -ne 0) { throw 'Windows Service registration failed.' }
}
$serviceSid = (New-Object Security.Principal.NTAccount $account).Translate([Security.Principal.SecurityIdentifier])
$stage = "$store.enrollment-$([Guid]::NewGuid().ToString('N'))"
$registered = $true
$addedBackupRight = $false
$addedBackupOperators = $false
$completed = $false
try {
[BackupAgentAccountRights]::Grant($serviceSid.Value, 'SeBackupPrivilege')
$addedBackupRight = $true
if ($EnableVss) {
    Write-Warning ("-EnableVss: adding $account to the local Backup Operators group. VSS requester activation of the Volume Shadow Copy Service COM server is granted to Backup Operators, " +
        "and the group carries SeBackupPrivilege and SeRestorePrivilege for VSS shadow-copy reads and restores. Normal file reads use only SeBackupPrivilege, and file restores use normal rights. " +
        "The account is NOT made a local administrator. Uninstall removes the membership again only if this installer added it.")
    $backupOperators = (New-Object Security.Principal.SecurityIdentifier 'S-1-5-32-551').Translate([Security.Principal.NTAccount]).Value.Split('\')[1]
    $already = @(Get-LocalGroupMember -Group $backupOperators -ErrorAction SilentlyContinue | Where-Object { $_.SID -eq $serviceSid })
    if ($already.Count -eq 0) {
        & net.exe localgroup $backupOperators $account /add | Out-Null
        if ($LASTEXITCODE -ne 0) { throw 'The service account could not be added to Backup Operators.' }
        $addedBackupOperators = $true
        Set-ItemProperty -Path "HKLM:\SYSTEM\CurrentControlSet\Services\$ServiceName" -Name BackupOperatorsAddedByInstaller -Type DWord -Value 1
    }
}
    if (-not (Test-Path -LiteralPath $store)) { New-ProtectedDirectory $store $serviceSid }
    New-ProtectedDirectory $stage $serviceSid
    & icacls.exe $binary /grant "${account}:(OI)(CI)RX" /T /Q | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'The service could not be granted read/execute access to the published binaries.' }
    $updateStage = Assert-SafePath "$store.updates"
    Assert-OutsideBinaries $updateStage
    New-ProtectedDirectory $updateStage $serviceSid
    foreach ($directory in @($data, $stagingDirectory)) {
        $null = Assert-SafePath $directory
        if (-not (Test-Path -LiteralPath $directory)) { New-ProtectedDirectory $directory $serviceSid }
    }
    $restoredDirectory = Join-Path $data 'restored'
    $storageDirectory = Join-Path $data 'storage'
    foreach ($directory in @($restoredDirectory, $storageDirectory)) {
        $null = Assert-SafePath $directory
        if (-not (Test-Path -LiteralPath $directory)) { New-ProtectedDirectory $directory $serviceSid }
    }
    foreach ($directory in $validatedWriteRoots) {
        & icacls.exe $directory /grant "${account}:(OI)(CI)M" /Q | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "The service could not be granted write access to $directory." }
    }
    $sqlAccounts = @(Get-SqlServerServiceSid)
    foreach ($sid in $sqlAccounts) {
        & icacls.exe $data /grant "*${sid}:(RX)" /Q | Out-Null
        & icacls.exe $stagingDirectory /grant "*${sid}:(OI)(CI)M" /Q | Out-Null
        if ($LASTEXITCODE -ne 0) { throw 'The SQL Server service account could not be granted access to the staging folder.' }
    }
    if ($sqlAccounts.Count -gt 0) { Write-Host "SQL Server service account(s) granted write access to $stagingDirectory only." }
    $postgreSqlTools = Find-PostgreSqlTools
    $control = Join-Path $binary 'update-control'
    $releases = Join-Path $binary 'releases'
    $null = Assert-SafePath $control
    $null = Assert-SafePath $releases
    $null = New-Item -ItemType Directory -Path $control -Force
    $null = New-Item -ItemType Directory -Path $releases -Force
    $settingsPath = Join-Path $control 'update-settings.json'
    $savedKeys = @{}
    if (Test-Path -LiteralPath $settingsPath) {
        $saved = Get-Content -LiteralPath $settingsPath -Raw | ConvertFrom-Json
        foreach ($key in $saved.TrustedKeys.PSObject.Properties) { $savedKeys[$key.Name] = $key.Value }
    }
    $TrustedUpdateKeys = Select-UpdateKeys $TrustedUpdateKeys $savedKeys $PackagedUpdateKeys
    $settings = @{ Root = $binary; Staging = $updateStage; Store = $store; RuntimeConfiguration = (Join-Path $binary 'appsettings.json'); TrustedKeys = $TrustedUpdateKeys }
    if ($Instance) { $settings.Instance = $Instance }
    [IO.File]::WriteAllText($settingsPath, ($settings | ConvertTo-Json -Depth 5), (New-Object Text.UTF8Encoding $false))
    $releaseVersion = [Diagnostics.FileVersionInfo]::GetVersionInfo($executable).ProductVersion.Split('+')[0]
    $parsedVersion = $null
    if (-not [Version]::TryParse($releaseVersion, [ref]$parsedVersion) -or $parsedVersion.ToString() -ne $releaseVersion) { throw 'Publish a canonical numeric agent version before installing.' }
    if (-not $keepActive) {
        $active = @{ Version = $releaseVersion; Executable = $executable } | ConvertTo-Json
        [IO.File]::WriteAllText((Join-Path $control 'active.json'), $active, (New-Object Text.UTF8Encoding $false))
    }
    $action = New-ScheduledTaskAction -Execute $executable -Argument "--apply-update `"$settingsPath`"" -WorkingDirectory $binary
    $principal = New-ScheduledTaskPrincipal -UserId 'SYSTEM' -LogonType ServiceAccount -RunLevel Highest
    $taskSettings = New-ScheduledTaskSettingsSet -MultipleInstances IgnoreNew -ExecutionTimeLimit (New-TimeSpan -Minutes 10) -RestartCount 3 -RestartInterval (New-TimeSpan -Minutes 1)
    $null = Register-ScheduledTask -TaskName $UpdateTask -Action $action -Principal $principal -Settings $taskSettings -Trigger (New-ScheduledTaskTrigger -AtStartup) -Force
    $scheduler = New-Object -ComObject 'Schedule.Service'
    $scheduler.Connect()
    $task = $scheduler.GetFolder('\').GetTask($UpdateTask)
    $task.SetSecurityDescriptor("D:P(A;;GA;;;SY)(A;;GA;;;BA)(A;;GRGX;;;$($serviceSid.Value))", 0)
    Add-Type -AssemblyName System.Security
    $request = @{ server = $BackendUri; token = $EnrollmentToken; name = $AgentName } | ConvertTo-Json -Compress
    $plain = [Text.Encoding]::UTF8.GetBytes($request)
    $entropy = [Text.Encoding]::UTF8.GetBytes('backup-platform/agent/enrollment-request/v1')
    try { $encrypted = [Security.Cryptography.ProtectedData]::Protect($plain, $entropy, [Security.Cryptography.DataProtectionScope]::LocalMachine) }
    finally { [Array]::Clear($plain, 0, $plain.Length); $request = $null; $EnrollmentToken = $null }
    $requestPath = Join-Path $stage 'request.bin'
    [IO.File]::WriteAllBytes($requestPath, $encrypted)
    $certificateFile = Join-Path $store 'client-certificate.pfx'
    $managed = @("Agent__CredentialStoreDirectory=$store", "Agent__Updates__SettingsFile=$settingsPath",
        'Agent__Backup__Staging__Mapping=SameHost', "Agent__Backup__Staging__AgentDirectory=$stagingDirectory",
        "AGENT_MTLS_CERTIFICATE_PASSWORD_FILE=$(Join-Path $store 'client-certificate.pass')")
    for ($index = 0; $index -lt $FileRoots.Count; $index++) { $managed += "Agent__Backup__BrowseRoots__$index=$($FileRoots[$index])" }
    if ($postgreSqlTools) { $managed += "Agent__Backup__PostgreSql__ClientToolsDirectory=$postgreSqlTools" }
    if ($BackendUri) { $managed += "Agent__Backend__BaseUri=$BackendUri" }
    if ($Instance) { $managed += "Agent__Instance=$Instance" }
    if (Test-Path -LiteralPath $certificateFile) { $managed += "AGENT_MTLS_CERTIFICATE_PATH=$certificateFile" }
    $previousEnvironment = if ($script:PreviousService) { $script:PreviousService.Environment } else { @() }
    $environment = Merge-ServiceEnvironment $previousEnvironment $managed
    Set-ItemProperty -Path "HKLM:\SYSTEM\CurrentControlSet\Services\$ServiceName" -Name Environment -Type MultiString -Value $environment
    Set-ServiceExecutable "`"$executable`" --service-enroll `"$requestPath`" `"$store`""
    Start-Service $ServiceName
    $resultPath = Join-Path $stage 'result.json'
    $deadline = [DateTime]::UtcNow.AddSeconds(120)
    while (-not (Test-Path -LiteralPath $resultPath)) {
        if ([DateTime]::UtcNow -ge $deadline) { throw 'Service enrollment timed out. Any saved identity was preserved; check the wizard before retrying.' }
        Start-Sleep -Milliseconds 250
    }
    $service = Get-Service $ServiceName
    $service.WaitForStatus('Stopped', [TimeSpan]::FromSeconds(30))
    $service.Dispose()
    $result = Get-Content -LiteralPath $resultPath -Raw | ConvertFrom-Json
    if (-not $result.success) { throw $result.message }
    if (Test-Path -LiteralPath $certificateFile) {
        $environment = Merge-ServiceEnvironment $environment @("AGENT_MTLS_CERTIFICATE_PATH=$certificateFile")
        Set-ItemProperty -Path "HKLM:\SYSTEM\CurrentControlSet\Services\$ServiceName" -Name Environment -Type MultiString -Value $environment
    }
    Set-ServiceExecutable "`"$executable`""
    & sc.exe config $ServiceName start= delayed-auto | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'Windows Service runtime configuration failed.' }
    & sc.exe description $ServiceName 'Connects this machine to the Backup Platform and runs backup work for it.' | Out-Null
    & sc.exe failure $ServiceName reset= 86400 actions= restart/5000/restart/30000/restart/60000 | Out-Null
    & sc.exe failureflag $ServiceName 1 | Out-Null
    Start-Service $ServiceName
    $completed = $true
    Write-Host "$ServiceName identity verified and service started as $account. The backend will show Online after heartbeat and capability sync."
}
finally {
    if ($addedBackupRight -and -not $completed) {
        [BackupAgentAccountRights]::Revoke($serviceSid.Value, 'SeBackupPrivilege')
    }
    if ($addedBackupOperators -and -not $completed) {
        & net.exe localgroup $backupOperators $account /delete | Out-Null
        if ($LASTEXITCODE -ne 0) {
            Set-ItemProperty -Path "HKLM:\SYSTEM\CurrentControlSet\Services\$ServiceName" -Name BackupOperatorsAddedByInstaller -Type DWord -Value 1 -ErrorAction SilentlyContinue
            Write-Error "Install failed AND $account could not be removed from $backupOperators. Remove it manually (net localgroup `"$backupOperators`" `"$account`" /delete) or run Uninstall-BackupAgentService.ps1." -ErrorAction Continue
        }
        else { Remove-ItemProperty -Path "HKLM:\SYSTEM\CurrentControlSet\Services\$ServiceName" -Name BackupOperatorsAddedByInstaller -ErrorAction SilentlyContinue }
    }
    if ($registered -and (Test-Path -LiteralPath $stage)) {
        $running = Get-Service $ServiceName -ErrorAction SilentlyContinue
        if ($running -and $running.Status -ne 'Stopped' -and -not (Test-Path -LiteralPath (Join-Path $stage 'result.json'))) {
            Stop-Service $ServiceName -Force -ErrorAction SilentlyContinue
        }
        try { Set-ServiceExecutable "`"$executable`"" }
        finally {
            $null = Assert-SafePath $stage
            Remove-Item -LiteralPath $stage -Recurse -Force
        }
    }
    if (-not $completed -and $script:PreviousService) { Restore-ServiceState $script:PreviousService }
}
    } $BinaryDirectory $BackendUri $EnrollmentToken $AgentName $StoreDirectory $TrustedUpdateKeys $PackagedUpdateKeys $EnableVss $DataDirectory $WriteRoots
}
$names = Get-AgentNames $Instance ([Environment]::GetFolderPath('ProgramFiles')) ([Environment]::GetFolderPath('CommonApplicationData'))
$ServiceName = $names.Service
$UpdateTask = $names.Task
if (-not $StoreDirectory) { $StoreDirectory = $names.Store }
if (-not $DataDirectory) { $DataDirectory = $names.Data }
if ($BinaryDirectory) {
    $current = [Security.Principal.WindowsIdentity]::GetCurrent()
    $principal = New-Object Security.Principal.WindowsPrincipal $current
    if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) { throw 'Run PowerShell as Administrator.' }
    try { Install-AgentService -BinaryDirectory $BinaryDirectory -BackendUri $BackendUri -EnrollmentToken $EnrollmentToken -AgentName $AgentName -StoreDirectory $StoreDirectory -TrustedUpdateKeys $TrustedUpdateKeys -PackagedUpdateKeys $PackagedUpdateKeys -EnableVss:$EnableVss -DataDirectory $DataDirectory -WriteRoots $WriteRoots }
    catch { Start-PreviousService $script:PreviousService; throw }
    return
}
if ($Interactive -and $NonInteractive) { Fail 'Choose only one interaction mode.' 'Yalnizca bir etkilesim kipi secin.' }
$installPath = Assert-SafePath $names.Install
$storePath = Assert-SafePath $names.Store
$hasIdentity = Test-Path -LiteralPath (Join-Path $storePath 'agent-identity.bin')
$canPrompt = -not $NoPrompt -and -not [Console]::IsInputRedirected
$guided = $Interactive -or (-not $NonInteractive -and $canPrompt -and ([string]::IsNullOrWhiteSpace($Server) -or ([string]::IsNullOrWhiteSpace($Token) -and -not $hasIdentity)))
if ($guided -and -not $canPrompt) { Fail 'Interactive mode requires a terminal.' 'Etkilesimli kip icin terminal gerekir.' }
if ($guided) {
    Write-Host (Text 'Backup Platform agent installation' 'Backup Platform ajan kurulumu')
    Write-Host (Text '1. Use a trusted HTTPS server address and a one-time token from Add agent.' '1. Guvenilir HTTPS sunucu adresini ve Ajan ekle ekranindaki tek kullanimlik kayit anahtarini kullanin.')
    if ([string]::IsNullOrWhiteSpace($Server)) { $Server = Read-Host (Text 'Server address' 'Sunucu adresi') }
    if ([string]::IsNullOrWhiteSpace($Token) -and -not $hasIdentity) {
        $secure = Read-Host (Text 'Enrollment token (hidden)' 'Kayit anahtari (gizli)') -AsSecureString
        $pointer = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($secure)
        try { $Token = [Runtime.InteropServices.Marshal]::PtrToStringBSTR($pointer) }
        finally { [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($pointer); $secure.Dispose() }
    }
    Write-Host (Text '2. Choose the display name; Enter accepts the machine name.' '2. Gorunen adi secin; Enter tusu makine adini kabul eder.')
    if ([string]::IsNullOrWhiteSpace($AgentName)) { $AgentName = Read-Host ((Text 'Agent name' 'Ajan adi') + " [$env:COMPUTERNAME]") }
}
if ([string]::IsNullOrWhiteSpace($AgentName)) { $AgentName = $env:COMPUTERNAME }
$uri = $null
if (-not [Uri]::TryCreate($Server, [UriKind]::Absolute, [ref] $uri) -or $uri.Scheme -ne 'https' -or -not $uri.Host -or $uri.UserInfo -or $uri.Query -or $uri.Fragment -or $Server -match '[\s\\\x00-\x1F\x7F]') {
    Fail 'Use an absolute HTTPS server address without credentials, query or fragment.' 'Kimlik bilgisi, sorgu veya parca icermeyen mutlak HTTPS sunucu adresi kullanin.'
}
if ($Sha256 -and $Sha256 -cnotmatch '^[0-9a-fA-F]{64}$') { Fail 'The -Sha256 value must be 64 hexadecimal characters.' '-Sha256 degeri 64 onaltilik karakter olmalidir.' }
if ($Token -and ($Token -cnotmatch '^[0-9a-fA-F]{32}\.[A-Za-z0-9_-]{43}$' -or $Token.StartsWith('00000000000000000000000000000000.'))) {
    Fail 'A complete valid enrollment token is required; automatic mode never prompts.' 'Eksiksiz ve gecerli kayit anahtari zorunludur; otomatik kip soru sormaz.'
}
if (-not $Token -and ($ReplaceExisting -or -not $hasIdentity)) {
    Fail 'A complete valid enrollment token is required; automatic mode never prompts.' 'Eksiksiz ve gecerli kayit anahtari zorunludur; otomatik kip soru sormaz.'
}
if ([string]::IsNullOrWhiteSpace($AgentName) -or $AgentName.Length -gt 255 -or $AgentName -match '\p{Cc}') {
    Fail 'Agent name must contain 1-255 characters without control characters.' 'Ajan adi denetim karakteri icermeyen 1-255 karakter olmalidir.'
}
if ($env:OS -ne 'Windows_NT' -or -not [Environment]::Is64BitOperatingSystem -or $env:PROCESSOR_ARCHITECTURE -eq 'ARM64' -or $env:PROCESSOR_ARCHITEW6432 -eq 'ARM64') {
    Fail 'Only Windows x64 is supported.' 'Yalnizca Windows x64 desteklenir.'
}
$current = [Security.Principal.WindowsIdentity]::GetCurrent()
$principal = New-Object Security.Principal.WindowsPrincipal $current
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Fail 'Run PowerShell as Administrator.' 'PowerShell uygulamasini yonetici olarak calistirin.'
}
$Server = $uri.AbsoluteUri.TrimEnd('/')
$existing = [bool]((Get-Service -Name $ServiceName -ErrorAction SilentlyContinue) -or (Test-Path -LiteralPath $installPath) -or (Test-Path -LiteralPath $storePath))
if ($existing -and -not $ReplaceExisting) {
    Fail 'An agent is already installed; uninstall it first or add -ReplaceExisting to purge it explicitly.' 'Ajan zaten kurulu; once kaldirin veya acikca silmek icin -ReplaceExisting ekleyin.'
}
if ($guided) {
    Write-Host (Text '3. Installation summary (token hidden)' '3. Kurulum ozeti (kayit anahtari gizli)')
    Write-Host "  $Server`n  $AgentName`n  $installPath`n  $ServiceName / NT SERVICE\$ServiceName"
    Write-Host (Text 'Enrollment runs as the service account; the permanent identity is protected for that account.' 'Kayit hizmet hesabiyla yapilir; kalici kimlik bu hesap icin korunur.')
    $answer = Read-Host (Text 'Install? [y/N]' 'Kurulsun mu? [e/H]')
    $accepted = if ($Language -eq 'tr') { '^[eE]$' } else { '^[yY]$' }
    if ($answer -notmatch $accepted) { Write-Host (Text 'Installation cancelled.' 'Kurulum iptal edildi.'); return }
}
$work = Join-Path ([Environment]::GetFolderPath('CommonApplicationData')) ('BackupAgent-install-' + [Guid]::NewGuid().ToString('N'))
$null = Assert-SafePath $work
New-ProtectedDirectory $work
try {
    Write-Host (Text 'Downloading and validating the agent package...' 'Ajan paketi indiriliyor ve dogrulaniyor...')
    $archivePath = Join-Path $work 'agent.zip'
    [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
    try { Invoke-WebRequest -Uri "$Server/api/agent-dist/packages/win-x64" -OutFile $archivePath -UseBasicParsing -MaximumRedirection 0 }
    catch { Fail 'Package download failed; verify HTTPS trust and package availability.' 'Paket indirilemedi; HTTPS guvenini ve paket kullanilabilirligini denetleyin.' }
    $expectedHash = $Sha256.ToLowerInvariant()
    if (-not $expectedHash) {
        try {
            $sums = (Invoke-WebRequest -Uri "$Server/api/agent-dist/SHA256SUMS.txt" -UseBasicParsing -MaximumRedirection 0).Content
            if ($sums -is [byte[]]) { $sums = [Text.Encoding]::UTF8.GetString($sums) }
        } catch { Fail 'Checksum list download failed; nothing was installed.' 'Saglama toplami listesi indirilemedi; kurulum yapilmadi.' }
        $expectedHash = Get-PackageChecksum $sums 'backup-agent-win-x64.zip'
        if (-not $expectedHash) { Fail 'The server publishes no checksum for this package; nothing was installed.' 'Sunucu bu paket icin saglama toplami yayinlamiyor; kurulum yapilmadi.' }
    }
    if ((Get-FileHash -LiteralPath $archivePath -Algorithm SHA256).Hash.ToLowerInvariant() -cne $expectedHash) {
        Fail 'Package SHA-256 mismatch; nothing was installed.' 'Paket SHA-256 degeri eslesmiyor; kurulum yapilmadi.'
    }
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $archive = [IO.Compression.ZipFile]::OpenRead($archivePath)
    $entries = @()
    $roots = New-Object 'Collections.Generic.HashSet[string]' ([StringComparer]::Ordinal)
    $paths = New-Object 'Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
    try {
        foreach ($entry in $archive.Entries) {
            $name = $entry.FullName.TrimEnd('/')
            $parts = $name.Split('/')
            $kind = ($entry.ExternalAttributes -shr 16) -band 0xF000
            if (-not $name -or $entry.FullName.Contains('\') -or $entry.FullName.StartsWith('/') -or $kind -notin @(0, 0x4000, 0x8000) -or -not $paths.Add($name)) { throw 'Unsafe archive entry.' }
            foreach ($part in $parts) {
                if ($part -in @('', '.', '..') -or $part -match '[<>:"|?*\x00-\x1F]' -or $part -match '[. ]$' -or $part -match '^(?i:CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(?:\.|$)') { throw 'Unsafe archive path.' }
            }
            $null = $roots.Add($parts[0])
            $entries += $entry
        }
        if ($roots.Count -ne 1) { throw 'Expected one archive root.' }
        $root = @($roots)[0]
        if ($root -cnotmatch '^backup-agent-win-x64-\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?$' -or -not $paths.Contains("$root/bin/BackupPlatform.Agent.Host.exe") -or -not $paths.Contains("$root/install.ps1")) { throw 'Invalid release layout.' }
        $package = Join-Path $work 'package'
        New-ProtectedDirectory $package
        foreach ($entry in $entries) {
            if ($entry.FullName.TrimEnd('/') -eq $root) { continue }
            $relative = $entry.FullName.Substring($root.Length + 1)
            $target = Join-Path $package $relative
            if ($entry.FullName.EndsWith('/')) { $null = [IO.Directory]::CreateDirectory($target); continue }
            $null = [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($target))
            $source = $entry.Open()
            try {
                $destination = New-Object IO.FileStream($target, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::None)
                try { $source.CopyTo($destination) } finally { $destination.Dispose() }
            } finally { $source.Dispose() }
        }
    } catch { Fail 'The package is invalid or unsafe; nothing was installed.' 'Paket gecersiz veya guvensiz; kurulum yapilmadi.' }
    finally { $archive.Dispose() }
    $archiveKeys = Read-PackagedUpdateKeys (Join-Path $package 'trusted-update-keys.json')
    if ($PackagedUpdateKeys.Count -eq 0) { $PackagedUpdateKeys = $archiveKeys }
    elseif ($archiveKeys.Count -ne 0) {
        if ($PackagedUpdateKeys.Count -ne $archiveKeys.Count) { throw 'Packaged update trust does not match the installer.' }
        foreach ($key in $PackagedUpdateKeys.Keys) {
            if (-not $archiveKeys.ContainsKey($key) -or $archiveKeys[$key] -cne $PackagedUpdateKeys[$key]) { throw 'Packaged update trust does not match the installer.' }
        }
    }
    if ($existing -and $ReplaceExisting) {
        Write-Host (Text 'Removing the existing agent installation...' 'Mevcut ajan kurulumu kaldiriliyor...')
        Remove-ExistingAgent $installPath $storePath
    }
    try {
        [IO.Directory]::Move($package, $installPath)
        Install-AgentService -BinaryDirectory (Join-Path $installPath 'bin') -BackendUri $Server -EnrollmentToken $Token -AgentName $AgentName -StoreDirectory $storePath -TrustedUpdateKeys $TrustedUpdateKeys -PackagedUpdateKeys $PackagedUpdateKeys -EnableVss:$EnableVss -WriteRoots $WriteRoots -DataDirectory $DataDirectory *> $null
        $service = Get-Service -Name $ServiceName
        try { $service.WaitForStatus('Running', [TimeSpan]::FromSeconds(30)); $service.Refresh(); if ($service.Status -ne 'Running') { throw 'Service is not running.' } }
        finally { $service.Dispose() }
        $configuration = Get-CimInstance Win32_Service -Filter "Name='$ServiceName'"
        if ($configuration.StartName -ne "NT SERVICE\$ServiceName" -or $configuration.StartMode -ne 'Auto') { throw 'Unexpected service configuration.' }
    } catch {
        Fail "Service enrollment or activation failed ($($_.Exception.Message)). The installation was preserved; the token may have been consumed. Check Windows service events and the server before retrying." "Hizmet kaydi veya etkinlestirme basarisiz ($($_.Exception.Message)). Kurulum korundu; anahtar kullanilmis olabilir. Yeniden denemeden once Windows hizmet olaylarini ve sunucuyu denetleyin."
    }
    Write-Host (Text 'Agent installed; the automatic service is running. Confirm Online in Agents after heartbeat.' 'Ajan kuruldu; otomatik hizmet calisiyor. Yasam sinyalinden sonra Ajanlar sayfasinda cevrimici durumunu dogrulayin.')
} finally {
    $Token = $null
    if (Test-Path -LiteralPath $work) { $null = Assert-SafePath $work; Remove-Item -LiteralPath $work -Recurse -Force }
}
