<#
.SYNOPSIS
Installs the agent using its real Windows Service enrollment (DPAPI CurrentUser).
.DESCRIPTION
Run in elevated Windows PowerShell. Use -Interactive for guided installation, or
-NonInteractive -Server HTTPS_URL -Token TOKEN for unattended installation.
For a published binary directory, use -BinaryDirectory with -BackendUri and
-EnrollmentToken, or omit the token to verify an existing identity.
An existing installation (BackupAgent service, %ProgramFiles%\BackupAgent, %ProgramData%\BackupAgent) is never removed implicitly.
-Instance NAME installs a separate agent beside it: service BackupAgent-NAME, update task BackupAgentUpdate-NAME,
%ProgramFiles%\BackupAgent-NAME, %ProgramData%\BackupAgent-NAME and %ProgramData%\BackupAgentData-NAME. Use the same -Instance for reruns and upgrades.
A rerun on an enrolled host keeps its identity, verifies it against the requested server and starts the service; the token is not used.
A newer package is validated first and then swapped in; the previous version, service configuration and identity are restored when
the upgrade fails. A different server, or an installation registered with another identity store, fails without changing anything.
-ReplaceExisting is the explicit purge: it removes the service, binaries and the agent identity and enrolls again with the token.
Backups already stored in backup storage locations are never deleted. -NoPrompt declares that nobody can answer (a hidden console,
as in the setup wizard, looks like a terminal but is not one).
#>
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
    [string] $Instance
)
$ErrorActionPreference = 'Stop'
function Text([string] $English, [string] $Turkish) {
    if ($Language -eq 'tr') { return $Turkish }
    return $English
}
function Fail([string] $English, [string] $Turkish) { throw (Text $English $Turkish) }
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
# Exactly one well-formed sha256sum line for the file name, else an empty string
function Get-PackageChecksum([string] $List, [string] $FileName) {
    $hits = @(($List -split "`n") | ForEach-Object { $_.TrimEnd("`r") } | Where-Object { $_ -cmatch '^[0-9a-f]{64}  \S+$' -and $_.Substring(66) -ceq $FileName })
    if ($hits.Count -eq 1) { return $hits[0].Substring(0, 64) }
    return ''
}
function Get-InstallPlan([string] $InstalledVersion, [string] $PackageVersion, [string] $InstalledServer, [string] $RequestedServer) {
    if ($InstalledServer -and $RequestedServer -and ([Uri] $InstalledServer).AbsoluteUri.TrimEnd('/') -ne ([Uri] $RequestedServer).AbsoluteUri.TrimEnd('/')) { return 'wrong-server' }
    if (-not $InstalledVersion) { return 'install' }
    if ([Version] $PackageVersion -gt [Version] $InstalledVersion) { return 'upgrade' }
    return 'rerun'
}
# The running release: update-control\active.json (the self-updater moves it), else the packaged executable.
function Get-InstalledVersion([string] $InstallPath) {
    $executable = Join-Path $InstallPath 'bin\BackupPlatform.Agent.Host.exe'
    if (-not (Test-Path -LiteralPath $executable -PathType Leaf)) { return }
    $active = Join-Path $InstallPath 'bin\update-control\active.json'
    if (Test-Path -LiteralPath $active -PathType Leaf) {
        $version = (Get-Content -LiteralPath $active -Raw | ConvertFrom-Json).Version
        if ($version) { return $version }
    }
    return [Diagnostics.FileVersionInfo]::GetVersionInfo($executable).ProductVersion.Split('+')[0]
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
# Same protections as Uninstall-BackupAgentService.ps1 -RemoveIdentity: only the agent credential store files may be present.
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
# The update staging directory the service installer creates next to the store ("<store>.updates"): only the agent's own staged releases, so refuse reparse points anywhere inside it.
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
    # Validate every target before touching the service so a failed check removes nothing.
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
    }
    if ([Diagnostics.EventLog]::SourceExists($ServiceName)) { Remove-EventLog -Source $ServiceName }
    foreach ($store in $stores) { if (Test-Path -LiteralPath $store) { Remove-Item -LiteralPath $store -Recurse -Force } }
    foreach ($stage in $stages) { if (Test-Path -LiteralPath $stage) { Remove-Item -LiteralPath $stage -Recurse -Force } }
    if (Test-Path -LiteralPath $InstallPath) { Remove-Item -LiteralPath $InstallPath -Recurse -Force }
}
function Install-AgentService {
    param([string] $BinaryDirectory, [string] $BackendUri, [string] $EnrollmentToken, [string] $AgentName,
        [string] $StoreDirectory, [hashtable] $TrustedUpdateKeys, [hashtable] $PackagedUpdateKeys, [switch] $EnableVss, [string] $DataDirectory)
    & {
        param($BinaryDirectory, $BackendUri, $EnrollmentToken, $AgentName, $StoreDirectory, $TrustedUpdateKeys, $PackagedUpdateKeys, $EnableVss, $DataDirectory)
$ErrorActionPreference = 'Stop'
$script:PreviousService = $null
$account = "NT SERVICE\$ServiceName"

function Set-ServiceExecutable([string] $Path) {
    # CIM passes the exact command line to SCM. Windows PowerShell 5 native argument
    # marshalling strips embedded quotes, making sc.exe binPath unsafe for paths with spaces.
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
# Local SQL Server services; LocalSystem is skipped because SYSTEM already has access to every agent directory.
function Get-SqlServerServiceSid {
    foreach ($service in @(Get-CimInstance Win32_Service | Where-Object { $_.PathName -match 'sqlservr\.exe' -and $_.StartName })) {
        try { (New-Object Security.Principal.NTAccount $service.StartName).Translate([Security.Principal.SecurityIdentifier]).Value } catch { }
    }
}
# The newest PostgreSQL client tools installed in the default location (pg_dump and pg_restore side by side); empty when there are none.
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
$backupsDirectory = Join-Path $data 'backups'
$executable = Join-Path $binary 'BackupPlatform.Agent.Host.exe'
if (-not (Test-Path -LiteralPath $executable -PathType Leaf)) { throw 'BackupPlatform.Agent.Host.exe was not found in BinaryDirectory.' }
$null = Assert-SafePath $executable
$activeFile = Join-Path $binary 'update-control\active.json'
$keepActive = $false
if (Test-Path -LiteralPath $activeFile -PathType Leaf) {
    # A self-updated release newer than the packaged one stays the running release
    $active = Get-Content -LiteralPath $activeFile -Raw | ConvertFrom-Json
    $activeVersion = $null
    $packagedVersion = [Version] [Diagnostics.FileVersionInfo]::GetVersionInfo($executable).ProductVersion.Split('+')[0]
    if ([Version]::TryParse($active.Version, [ref] $activeVersion) -and $activeVersion -ge $packagedVersion -and
        $active.Executable.StartsWith("$binary\", [StringComparison]::OrdinalIgnoreCase) -and (Test-Path -LiteralPath $active.Executable -PathType Leaf)) {
        $executable = $active.Executable
        $keepActive = $true
    }
}
# Refuse executable replacement by an ordinary account rather than quietly installing a privileged service over it.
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
# An enrolled host never spends a token
if ($hasIdentity) { $EnrollmentToken = $null }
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
$addedBackupOperators = $false
$completed = $false
try {
if ($EnableVss) {
    Write-Warning ("-EnableVss: adding $account to the local Backup Operators group. Its token will then carry SeBackupPrivilege and SeRestorePrivilege (the agent does not enable them, " +
        "but the group can read and write any file once they are enabled). The account is NOT made a local administrator. Uninstall removes the membership again only if this installer added it.")
    $backupOperators = (New-Object Security.Principal.SecurityIdentifier 'S-1-5-32-551').Translate([Security.Principal.NTAccount]).Value.Split('\')[1]
    $already = @(Get-LocalGroupMember -Group $backupOperators -ErrorAction SilentlyContinue | Where-Object { $_.SID -eq $serviceSid })
    if ($already.Count -eq 0) {
        & net.exe localgroup $backupOperators $account /add | Out-Null
        if ($LASTEXITCODE -ne 0) { throw 'The service account could not be added to Backup Operators.' }
        # Armed before anything else can fail, so the finally block always knows this installer owns the membership.
        $addedBackupOperators = $true
        # Remembered so that uninstall removes only a membership this installer created.
        Set-ItemProperty -Path "HKLM:\SYSTEM\CurrentControlSet\Services\$ServiceName" -Name BackupOperatorsAddedByInstaller -Type DWord -Value 1
    }
}
    # Existing store protection is checked by the service itself, not rewritten by the interactive installer.
    if (-not (Test-Path -LiteralPath $store)) { New-ProtectedDirectory $store $serviceSid }
    New-ProtectedDirectory $stage $serviceSid
    # Grant only read/execute on published binaries; do not grant the service write access to its executable.
    & icacls.exe $binary /grant "${account}:(OI)(CI)RX" /T /Q | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'The service could not be granted read/execute access to the published binaries.' }
    $updateStage = Assert-SafePath "$store.updates"
    Assert-OutsideBinaries $updateStage
    New-ProtectedDirectory $updateStage $serviceSid
    # Backup working folders. Created once and never deleted by uninstall: the backups folder holds the backups stored on this machine.
    foreach ($directory in @($data, $stagingDirectory, $backupsDirectory)) {
        $null = Assert-SafePath $directory
        if (-not (Test-Path -LiteralPath $directory)) { New-ProtectedDirectory $directory $serviceSid }
    }
    # A local SQL Server writes its backup files into the staging folder, so its service account needs to reach and write there (and only there).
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
    # These inherit only the binary tree's administrator/SYSTEM writes and the service's RX.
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
        'Agent__Backup__Staging__Mapping=SameHost', "Agent__Backup__Staging__AgentDirectory=$stagingDirectory", "Agent__Backup__LocalStorage__RootDirectory=$backupsDirectory",
        "AGENT_MTLS_CERTIFICATE_PASSWORD_FILE=$(Join-Path $store 'client-certificate.pass')")
    if ($postgreSqlTools) { $managed += "Agent__Backup__PostgreSql__ClientToolsDirectory=$postgreSqlTools" }
    if ($BackendUri) { $managed += "Agent__Backend__BaseUri=$BackendUri" }
    if ($Instance) { $managed += "Agent__Instance=$Instance" }
    if (Test-Path -LiteralPath $certificateFile) { $managed += "AGENT_MTLS_CERTIFICATE_PATH=$certificateFile" }
    # Settings the operator added (feature flags, file sources) survive a rerun or an upgrade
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
    # The service account just obtained its client certificate (or already had one): the running service presents it and bearer-only access is refused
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
    # A failed install must not leave the extra group membership behind; one that was already there (not added here) is never touched.
    if ($addedBackupOperators -and -not $completed) {
        & net.exe localgroup $backupOperators $account /delete | Out-Null
        if ($LASTEXITCODE -ne 0) {
            # Keep the marker so uninstall retries the removal; the operator must know the account is still privileged.
            Set-ItemProperty -Path "HKLM:\SYSTEM\CurrentControlSet\Services\$ServiceName" -Name BackupOperatorsAddedByInstaller -Type DWord -Value 1 -ErrorAction SilentlyContinue
            Write-Error "Install failed AND $account could not be removed from $backupOperators. Remove it manually (net localgroup `"$backupOperators`" `"$account`" /delete) or run Uninstall-BackupAgentService.ps1." -ErrorAction Continue
        }
        else { Remove-ItemProperty -Path "HKLM:\SYSTEM\CurrentControlSet\Services\$ServiceName" -Name BackupOperatorsAddedByInstaller -ErrorAction SilentlyContinue }
    }
    # Remove the secret staging request even on failure; retain identity and the stopped service for diagnosis/reinstall.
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
    } $BinaryDirectory $BackendUri $EnrollmentToken $AgentName $StoreDirectory $TrustedUpdateKeys $PackagedUpdateKeys $EnableVss $DataDirectory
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
    try { Install-AgentService -BinaryDirectory $BinaryDirectory -BackendUri $BackendUri -EnrollmentToken $EnrollmentToken -AgentName $AgentName -StoreDirectory $StoreDirectory -TrustedUpdateKeys $TrustedUpdateKeys -PackagedUpdateKeys $PackagedUpdateKeys -EnableVss:$EnableVss -DataDirectory $DataDirectory }
    catch { Start-PreviousService $script:PreviousService; throw }
    return
}
if ($Interactive -and $NonInteractive) { Fail 'Choose only one interaction mode.' 'Yalnizca bir etkilesim kipi secin.' }
$installPath = Assert-SafePath $names.Install
$storePath = Assert-SafePath $names.Store
$hasIdentity = Test-Path -LiteralPath (Join-Path $storePath 'agent-identity.bin')
# SSH/ConPTY has a real console even when Windows reports no interactive desktop session. A hidden console (setup wizard) also looks like one, hence -NoPrompt.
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
$installedServer = Get-ServiceSetting 'Agent__Backend__BaseUri'
$registeredStore = Get-ServiceSetting 'Agent__CredentialStoreDirectory'
# Refused before anything is downloaded or touched
if ($existing -and -not $ReplaceExisting) {
    if ($registeredStore -and -not $registeredStore.Equals($storePath, [StringComparison]::OrdinalIgnoreCase)) {
        Fail 'The installed agent uses another identity store; nothing was changed. Use Uninstall-BackupAgentService.ps1 -RemoveIdentity, or add -ReplaceExisting to purge it explicitly.' 'Kurulu ajan baska bir kimlik deposu kullaniyor; hicbir sey degistirilmedi. Uninstall-BackupAgentService.ps1 -RemoveIdentity calistirin veya acikca silmek icin -ReplaceExisting ekleyin.'
    }
    if ((Get-InstallPlan (Get-InstalledVersion $installPath) '0.0.0' $installedServer $Server) -eq 'wrong-server') {
        Fail 'This agent is enrolled with a different server; nothing was changed. Use the server it was enrolled with, or purge it explicitly with -ReplaceExisting.' 'Bu ajan farkli bir sunucuya kayitli; hicbir sey degistirilmedi. Kayitli sunucuyu kullanin veya -ReplaceExisting ile acikca silin.'
    }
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
    # Without -Sha256 the expected hash comes from the same server: it detects corruption and mismatches, not a compromised server.
    # Pin the hash from the release SHA256SUMS.txt (-Sha256) to authenticate the package independently. TLS validation is never relaxed.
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
        # Strip exactly the validated release root; never search or flatten nested directories.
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
    # The new package is valid; only now may anything on the machine change.
    if ($existing -and $ReplaceExisting) {
        Write-Host (Text 'Removing the existing agent installation...' 'Mevcut ajan kurulumu kaldiriliyor...')
        Remove-ExistingAgent $installPath $storePath
        $existing = $false
        $installedServer = $null
    }
    $installedVersion = Get-InstalledVersion $installPath
    $packageVersion = [Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $package 'bin\BackupPlatform.Agent.Host.exe')).ProductVersion.Split('+')[0]
    $plan = Get-InstallPlan $installedVersion $packageVersion $installedServer $Server
    if ($plan -eq 'wrong-server') { Fail 'This agent is enrolled with a different server; nothing was changed.' 'Bu ajan farkli bir sunucuya kayitli; hicbir sey degistirilmedi.' }
    $serviceBefore = if (Get-Service -Name $ServiceName -ErrorAction SilentlyContinue) { Get-ServiceState }
    $backup = $null
    try {
        if ($plan -ne 'rerun') {
            if ($serviceBefore) {
                Stop-ScheduledTask -TaskName $UpdateTask -ErrorAction SilentlyContinue
                $running = Get-Service -Name $ServiceName
                if ($running.Status -ne 'Stopped') { Stop-Service -Name $ServiceName -Force; $running.WaitForStatus('Stopped', [TimeSpan]::FromSeconds(60)) }
                $running.Dispose()
            }
            if (Test-Path -LiteralPath $installPath) {
                $backup = "$installPath.previous-$([Guid]::NewGuid().ToString('N'))"
                [IO.Directory]::Move($installPath, $backup)
            }
            # Directory.Move refuses an existing destination; keep the protected ACL on the binary tree.
            [IO.Directory]::Move($package, $installPath)
            $savedSettings = if ($backup) { Join-Path $backup 'bin\update-control\update-settings.json' }
            if ($savedSettings -and (Test-Path -LiteralPath $savedSettings -PathType Leaf)) {
                # Keeps the trusted update keys of the previous installation
                $control = Join-Path $installPath 'bin\update-control'
                $null = [IO.Directory]::CreateDirectory($control)
                Copy-Item -LiteralPath $savedSettings -Destination $control
            }
        }
        Install-AgentService -BinaryDirectory (Join-Path $installPath 'bin') -BackendUri $Server -EnrollmentToken $Token -AgentName $AgentName -StoreDirectory $storePath -TrustedUpdateKeys $TrustedUpdateKeys -PackagedUpdateKeys $PackagedUpdateKeys -DataDirectory $DataDirectory *> $null
        $service = Get-Service -Name $ServiceName
        try { $service.WaitForStatus('Running', [TimeSpan]::FromSeconds(30)); $service.Refresh(); if ($service.Status -ne 'Running') { throw 'Service is not running.' } }
        finally { $service.Dispose() }
        $configuration = Get-CimInstance Win32_Service -Filter "Name='$ServiceName'"
        if ($configuration.StartName -ne "NT SERVICE\$ServiceName" -or $configuration.StartMode -ne 'Auto') { throw 'Unexpected service configuration.' }
    } catch {
        $failure = $_.Exception.Message
        if ($backup -and (Test-Path -LiteralPath $backup)) {
            $broken = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
            if ($broken -and $broken.Status -ne 'Stopped') { Stop-Service -Name $ServiceName -Force -ErrorAction SilentlyContinue; $broken.WaitForStatus('Stopped', [TimeSpan]::FromSeconds(60)) }
            if (Test-Path -LiteralPath $installPath) { Remove-Item -LiteralPath $installPath -Recurse -Force }
            [IO.Directory]::Move($backup, $installPath)
            $backup = $null
            if ($serviceBefore) { Restore-ServiceState $serviceBefore; Start-PreviousService $serviceBefore }
            Fail "The upgrade failed ($failure). The previous version, its configuration and the agent identity were restored." "Yukseltme basarisiz ($failure). Onceki surum, yapilandirmasi ve ajan kimligi geri yuklendi."
        }
        if ($serviceBefore) { Restore-ServiceState $serviceBefore; Start-PreviousService $serviceBefore }
        Fail "Service enrollment or activation failed ($failure). Any identity and installation were preserved; the token may have been consumed. Check Windows service events and the server before retrying." "Hizmet kaydi veya etkinlestirme basarisiz ($failure). Kimlik ve kurulum korundu; anahtar kullanilmis olabilir. Yeniden denemeden once Windows hizmet olaylarini ve sunucuyu denetleyin."
    }
    if ($backup) { Remove-Item -LiteralPath $backup -Recurse -Force }
    switch ($plan) {
        'rerun' { Write-Host (Text 'Agent already installed; its identity was verified, the token was not used and the service is running.' 'Ajan zaten kurulu; kimligi dogrulandi, kayit anahtari kullanilmadi ve hizmet calisiyor.') }
        'upgrade' { Write-Host (Text 'Agent upgraded; its identity and configuration were kept and the service is running.' 'Ajan yukseltildi; kimligi ve yapilandirmasi korundu ve hizmet calisiyor.') }
        default { Write-Host (Text 'Agent installed; the automatic service is running. Confirm Online in Agents after heartbeat.' 'Ajan kuruldu; otomatik hizmet calisiyor. Yasam sinyalinden sonra Ajanlar sayfasinda cevrimici durumunu dogrulayin.') }
    }
} finally {
    $Token = $null
    if (Test-Path -LiteralPath $work) { $null = Assert-SafePath $work; Remove-Item -LiteralPath $work -Recurse -Force }
}
