<#
.SYNOPSIS
Installs the agent using its real Windows Service enrollment (DPAPI CurrentUser).
.DESCRIPTION
Run in elevated Windows PowerShell. Use -Interactive for guided installation, or
-NonInteractive -Server HTTPS_URL -Token TOKEN for unattended installation.
For a published binary directory, use -BinaryDirectory with -BackendUri and
-EnrollmentToken, or omit the token to verify an existing identity.
An existing installation (BackupAgent service, %ProgramFiles%\BackupAgent, %ProgramData%\BackupAgent) is only replaced
after the new package was downloaded and validated, and only with consent: with a terminal the script asks (default
no); without one it refuses unless -ReplaceExisting (yes without asking) is given. -NoPrompt declares that nobody can answer
(a hidden console, as in the setup wizard, looks like a terminal but is not one): the script never prompts and refuses
instead, unless -ReplaceExisting is given. Replacing removes the service,
binaries and the agent identity (a new token is enrolled); backups already stored in backup storage locations are not deleted.
#>
[CmdletBinding()]
param(
    [string] $Server,
    [string] $Token,
    [string] $AgentName,
    [string] $BinaryDirectory,
    [string] $BackendUri,
    [string] $EnrollmentToken,
    [string] $StoreDirectory = (Join-Path ([Environment]::GetFolderPath('CommonApplicationData')) 'BackupAgent'),
    [hashtable] $TrustedUpdateKeys = @{},
    [switch] $EnableVss,
    [string] $DataDirectory = (Join-Path ([Environment]::GetFolderPath('CommonApplicationData')) 'BackupAgentData'),
    [switch] $Interactive,
    [switch] $NonInteractive,
    [switch] $ReplaceExisting,
    [switch] $NoPrompt,
    [ValidateSet('tr', 'en')] [string] $Language = 'en'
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
function Refuse-Existing { Fail 'An existing agent installation was found; nothing was replaced. Run Uninstall-BackupAgentService.ps1 -RemoveIdentity first, then run this installer again. Alternatively run it in a terminal to be asked, or add -ReplaceExisting to remove the existing agent and reinstall without asking.' 'Mevcut bir ajan kurulumu bulundu; hicbir sey degistirilmedi. Once Uninstall-BackupAgentService.ps1 -RemoveIdentity calistirin, ardindan bu kurulumu yeniden calistirin. Ya da sorulmasi icin bir terminalde calistirin, veya sormadan kaldirip yeniden kurmak icin -ReplaceExisting ekleyin.' }
# Same protections as Uninstall-BackupAgentService.ps1 -RemoveIdentity: only the agent credential store files may be present.
function Assert-PurgeStore([string] $Path) {
    $full = (Assert-SafePath $Path).TrimEnd('\')
    $forbidden = @([IO.Path]::GetPathRoot($full).TrimEnd('\'), $env:WINDIR, $env:ProgramFiles, ${env:ProgramFiles(x86)}, [Environment]::GetFolderPath('CommonApplicationData'), $env:USERPROFILE)
    if ($forbidden -contains $full) { Fail 'Refusing to remove a system, root or profile directory.' 'Sistem, kok veya profil dizini kaldirilmaz.' }
    if (Test-Path -LiteralPath $full) {
        if (-not (Test-Path -LiteralPath $full -PathType Container)) { Fail 'The identity store must be a directory.' 'Kimlik deposu bir dizin olmalidir.' }
        foreach ($item in Get-ChildItem -LiteralPath $full -Force) {
            if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { Fail 'Refusing removal through a reparse point.' 'Yeniden ayristirma noktasi uzerinden silme reddedildi.' }
            if ($item.PSIsContainer -or ($item.Name -ne 'agent-identity.bin' -and $item.Name -ne '.enrollment.lock' -and $item.Name -notmatch '^\.agent-identity\.bin\.[a-fA-F0-9]{32}\.tmp$')) {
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
    $environment = (Get-ItemProperty -Path 'HKLM:\SYSTEM\CurrentControlSet\Services\BackupAgent' -Name Environment -ErrorAction SilentlyContinue).Environment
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
    if (Get-ScheduledTask -TaskName 'BackupAgentUpdate' -ErrorAction SilentlyContinue) {
        Stop-ScheduledTask -TaskName 'BackupAgentUpdate' -ErrorAction SilentlyContinue
        Unregister-ScheduledTask -TaskName 'BackupAgentUpdate' -Confirm:$false
    }
    $service = Get-Service -Name BackupAgent -ErrorAction SilentlyContinue
    if ($service) {
        $marker = (Get-ItemProperty -Path 'HKLM:\SYSTEM\CurrentControlSet\Services\BackupAgent' -Name BackupOperatorsAddedByInstaller -ErrorAction SilentlyContinue).BackupOperatorsAddedByInstaller
        if ($marker -eq 1) {
            $backupOperators = (New-Object Security.Principal.SecurityIdentifier 'S-1-5-32-551').Translate([Security.Principal.NTAccount]).Value.Split('\')[1]
            & net.exe localgroup $backupOperators 'NT SERVICE\BackupAgent' /delete | Out-Null
        }
        if ($service.Status -ne 'Stopped') { Stop-Service -Name BackupAgent -Force; $service.WaitForStatus('Stopped', [TimeSpan]::FromSeconds(60)) }
        $service.Dispose()
        & sc.exe delete BackupAgent | Out-Null
        if ($LASTEXITCODE -ne 0) { Fail 'Windows Service removal failed.' 'Windows hizmeti kaldirilamadi.' }
    }
    if ([Diagnostics.EventLog]::SourceExists('BackupAgent')) { Remove-EventLog -Source 'BackupAgent' }
    foreach ($store in $stores) { if (Test-Path -LiteralPath $store) { Remove-Item -LiteralPath $store -Recurse -Force } }
    foreach ($stage in $stages) { if (Test-Path -LiteralPath $stage) { Remove-Item -LiteralPath $stage -Recurse -Force } }
    if (Test-Path -LiteralPath $InstallPath) { Remove-Item -LiteralPath $InstallPath -Recurse -Force }
}
function Install-AgentService {
    param([string] $BinaryDirectory, [string] $BackendUri, [string] $EnrollmentToken, [string] $AgentName,
        [string] $StoreDirectory, [hashtable] $TrustedUpdateKeys, [switch] $EnableVss, [string] $DataDirectory)
    & {
        param($BinaryDirectory, $BackendUri, $EnrollmentToken, $AgentName, $StoreDirectory, $TrustedUpdateKeys, $EnableVss, $DataDirectory)
$ErrorActionPreference = 'Stop'
$ServiceName = 'BackupAgent'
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
if (Get-Service -Name $ServiceName -ErrorAction SilentlyContinue) { throw 'BackupAgent already exists. Uninstall without -RemoveIdentity before reinstalling; its identity will be preserved.' }
$hasIdentity = Test-Path -LiteralPath (Join-Path $store 'agent-identity.bin')
if ($hasIdentity -and $EnrollmentToken) { throw 'This store is already enrolled. Identity was preserved and the token was not used. Omit EnrollmentToken to reinstall.' }
if (-not $hasIdentity) {
    $uri = $null
    if (-not [Uri]::TryCreate($BackendUri, [UriKind]::Absolute, [ref]$uri) -or $uri.Scheme -ne 'https' -or -not $uri.Host -or $uri.UserInfo -or $uri.Query -or $uri.Fragment) {
        throw 'BackendUri must be an absolute HTTPS address without user information, query or fragment.'
    }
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
    if ((Test-Path -LiteralPath $settingsPath) -and $TrustedUpdateKeys.Count -eq 0) {
        $saved = Get-Content -LiteralPath $settingsPath -Raw | ConvertFrom-Json
        foreach ($key in $saved.TrustedKeys.PSObject.Properties) { $TrustedUpdateKeys[$key.Name] = $key.Value }
    }
    $settings = @{ Root = $binary; Staging = $updateStage; Store = $store; RuntimeConfiguration = (Join-Path $binary 'appsettings.json'); TrustedKeys = $TrustedUpdateKeys }
    [IO.File]::WriteAllText($settingsPath, ($settings | ConvertTo-Json -Depth 5), (New-Object Text.UTF8Encoding $false))
    $releaseVersion = [Diagnostics.FileVersionInfo]::GetVersionInfo($executable).ProductVersion.Split('+')[0]
    $parsedVersion = $null
    if (-not [Version]::TryParse($releaseVersion, [ref]$parsedVersion) -or $parsedVersion.ToString() -ne $releaseVersion) { throw 'Publish a canonical numeric agent version before installing.' }
    $active = @{ Version = $releaseVersion; Executable = $executable } | ConvertTo-Json
    [IO.File]::WriteAllText((Join-Path $control 'active.json'), $active, (New-Object Text.UTF8Encoding $false))
    $action = New-ScheduledTaskAction -Execute $executable -Argument "--apply-update `"$settingsPath`"" -WorkingDirectory $binary
    $principal = New-ScheduledTaskPrincipal -UserId 'SYSTEM' -LogonType ServiceAccount -RunLevel Highest
    $taskSettings = New-ScheduledTaskSettingsSet -MultipleInstances IgnoreNew -ExecutionTimeLimit (New-TimeSpan -Minutes 10) -RestartCount 3 -RestartInterval (New-TimeSpan -Minutes 1)
    $null = Register-ScheduledTask -TaskName 'BackupAgentUpdate' -Action $action -Principal $principal -Settings $taskSettings -Trigger (New-ScheduledTaskTrigger -AtStartup) -Force
    $scheduler = New-Object -ComObject 'Schedule.Service'
    $scheduler.Connect()
    $task = $scheduler.GetFolder('\').GetTask('BackupAgentUpdate')
    $task.SetSecurityDescriptor("D:P(A;;GA;;;SY)(A;;GA;;;BA)(A;;GRGX;;;$($serviceSid.Value))", 0)
    Add-Type -AssemblyName System.Security
    $request = @{ server = $BackendUri; token = $EnrollmentToken; name = $AgentName } | ConvertTo-Json -Compress
    $plain = [Text.Encoding]::UTF8.GetBytes($request)
    $entropy = [Text.Encoding]::UTF8.GetBytes('backup-platform/agent/enrollment-request/v1')
    try { $encrypted = [Security.Cryptography.ProtectedData]::Protect($plain, $entropy, [Security.Cryptography.DataProtectionScope]::LocalMachine) }
    finally { [Array]::Clear($plain, 0, $plain.Length); $request = $null; $EnrollmentToken = $null }
    $requestPath = Join-Path $stage 'request.bin'
    [IO.File]::WriteAllBytes($requestPath, $encrypted)
    $environment = @("Agent__CredentialStoreDirectory=$store", "Agent__Updates__SettingsFile=$settingsPath",
        'Agent__Backup__Staging__Mapping=SameHost', "Agent__Backup__Staging__AgentDirectory=$stagingDirectory", "Agent__Backup__LocalStorage__RootDirectory=$backupsDirectory")
    if ($postgreSqlTools) { $environment += "Agent__Backup__PostgreSql__ClientToolsDirectory=$postgreSqlTools" }
    if ($BackendUri -and -not $hasIdentity) { $environment += "Agent__Backend__BaseUri=$BackendUri" }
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
    Set-ServiceExecutable "`"$executable`""
    & sc.exe config $ServiceName start= delayed-auto | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'Windows Service runtime configuration failed.' }
    & sc.exe description $ServiceName 'Connects this machine to the Backup Platform and runs backup work for it.' | Out-Null
    & sc.exe failure $ServiceName reset= 86400 actions= restart/5000/restart/30000/restart/60000 | Out-Null
    & sc.exe failureflag $ServiceName 1 | Out-Null
    Start-Service $ServiceName
    $completed = $true
    Write-Host 'BackupAgent identity verified and service started as NT SERVICE\BackupAgent. The backend will show Online after heartbeat and capability sync.'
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
}
    } $BinaryDirectory $BackendUri $EnrollmentToken $AgentName $StoreDirectory $TrustedUpdateKeys $EnableVss $DataDirectory
}
if ($BinaryDirectory) {
    $current = [Security.Principal.WindowsIdentity]::GetCurrent()
    $principal = New-Object Security.Principal.WindowsPrincipal $current
    if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) { throw 'Run PowerShell as Administrator.' }
    Install-AgentService -BinaryDirectory $BinaryDirectory -BackendUri $BackendUri -EnrollmentToken $EnrollmentToken -AgentName $AgentName -StoreDirectory $StoreDirectory -TrustedUpdateKeys $TrustedUpdateKeys -EnableVss:$EnableVss -DataDirectory $DataDirectory
    return
}
if ($Interactive -and $NonInteractive) { Fail 'Choose only one interaction mode.' 'Yalnizca bir etkilesim kipi secin.' }
# SSH/ConPTY has a real console even when Windows reports no interactive desktop session. A hidden console (setup wizard) also looks like one, hence -NoPrompt.
$canPrompt = -not $NoPrompt -and -not [Console]::IsInputRedirected
$guided = $Interactive -or (-not $NonInteractive -and $canPrompt -and ([string]::IsNullOrWhiteSpace($Server) -or [string]::IsNullOrWhiteSpace($Token)))
if ($guided -and -not $canPrompt) { Fail 'Interactive mode requires a terminal.' 'Etkilesimli kip icin terminal gerekir.' }
if ($guided) {
    Write-Host (Text 'Backup Platform agent installation' 'Backup Platform ajan kurulumu')
    Write-Host (Text '1. Use a trusted HTTPS server address and a one-time token from Add agent.' '1. Guvenilir HTTPS sunucu adresini ve Ajan ekle ekranindaki tek kullanimlik kayit anahtarini kullanin.')
    if ([string]::IsNullOrWhiteSpace($Server)) { $Server = Read-Host (Text 'Server address' 'Sunucu adresi') }
    if ([string]::IsNullOrWhiteSpace($Token)) {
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
if ($Token -cnotmatch '^[0-9a-fA-F]{32}\.[A-Za-z0-9_-]{43}$' -or $Token.StartsWith('00000000000000000000000000000000.')) {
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
$installPath = Assert-SafePath (Join-Path ([Environment]::GetFolderPath('ProgramFiles')) 'BackupAgent')
$storePath = Assert-SafePath (Join-Path ([Environment]::GetFolderPath('CommonApplicationData')) 'BackupAgent')
$existing = [bool]((Get-Service -Name BackupAgent -ErrorAction SilentlyContinue) -or (Test-Path -LiteralPath $installPath) -or (Test-Path -LiteralPath $storePath))
# No terminal and no explicit consent: refuse before downloading anything.
if ($existing -and -not $ReplaceExisting -and -not $canPrompt) { Refuse-Existing }
if ($guided) {
    Write-Host (Text '3. Installation summary (token hidden)' '3. Kurulum ozeti (kayit anahtari gizli)')
    Write-Host "  $Server`n  $AgentName`n  $installPath`n  BackupAgent / NT SERVICE\BackupAgent"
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
    # The new package is valid; only now may the old installation be removed.
    if ($existing) {
        if (-not $ReplaceExisting) {
            Write-Host (Text 'An existing agent installation was found:' 'Mevcut bir ajan kurulumu bulundu:')
            Write-Host ("  " + (Text 'Service: ' 'Hizmet: ') + $(if (Get-Service -Name BackupAgent -ErrorAction SilentlyContinue) { 'BackupAgent' } else { '-' }))
            Write-Host ("  " + (Text 'Install path: ' 'Kurulum yolu: ') + $installPath)
            Write-Host ("  " + (Text 'Identity store: ' 'Kimlik deposu: ') + $storePath)
            $enrolled = Get-ServiceSetting 'Agent__Backend__BaseUri'
            if ($enrolled) { Write-Host ("  " + (Text 'Server: ' 'Sunucu: ') + $enrolled) }
            Write-Host (Text 'Removing deletes the service, binaries and agent identity (re-enrollment with the new token). Backups already stored in backup storage locations are not deleted.' 'Kaldirma hizmeti, ikili dosyalari ve ajan kimligini siler (yeni anahtarla yeniden kayit yapilir). Yedekleme depolama konumlarindaki mevcut yedekler silinmez.')
            $answer = Read-Host (Text 'Remove it and reinstall? (y/n)' 'Mevcut ajan kurulumu bulundu. Kaldirilip yeniden kurulsun mu? (e/h)')
            $accepted = if ($Language -eq 'tr') { '^[eE]$' } else { '^[yY]$' }
            if ($answer -notmatch $accepted) { Refuse-Existing }
        }
        Write-Host (Text 'Removing the existing agent installation...' 'Mevcut ajan kurulumu kaldiriliyor...')
        Remove-ExistingAgent $installPath $storePath
    }
    # Directory.Move refuses an existing destination; keep the protected ACL on the binary tree.
    [IO.Directory]::Move($package, $installPath)
    try {
        # Execute the trusted package installer in memory without changing the machine's execution policy.
        $serviceInstaller = [scriptblock]::Create([IO.File]::ReadAllText((Join-Path $installPath 'install.ps1')))
        & $serviceInstaller -BinaryDirectory (Join-Path $installPath 'bin') -BackendUri $Server -EnrollmentToken $Token -AgentName $AgentName -StoreDirectory $storePath *> $null
        $service = Get-Service -Name BackupAgent
        try { $service.WaitForStatus('Running', [TimeSpan]::FromSeconds(30)); $service.Refresh(); if ($service.Status -ne 'Running') { throw 'Service is not running.' } }
        finally { $service.Dispose() }
        $configuration = Get-CimInstance Win32_Service -Filter "Name='BackupAgent'"
        if ($configuration.StartName -ne 'NT SERVICE\BackupAgent' -or $configuration.StartMode -ne 'Auto') { throw 'Unexpected service configuration.' }
    } catch {
        Fail 'Service enrollment or activation failed. Any identity and installation were preserved; the token may have been consumed. Check Windows service events and the server before retrying.' 'Hizmet kaydi veya etkinlestirme basarisiz. Kimlik ve kurulum korundu; anahtar kullanilmis olabilir. Yeniden denemeden once Windows hizmet olaylarini ve sunucuyu denetleyin.'
    }
    Write-Host (Text 'Agent installed; the automatic service is running. Confirm Online in Agents after heartbeat.' 'Ajan kuruldu; otomatik hizmet calisiyor. Yasam sinyalinden sonra Ajanlar sayfasinda cevrimici durumunu dogrulayin.')
} finally {
    $Token = $null
    if (Test-Path -LiteralPath $work) { $null = Assert-SafePath $work; Remove-Item -LiteralPath $work -Recurse -Force }
}
