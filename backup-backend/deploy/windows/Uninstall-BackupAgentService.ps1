<#
.SYNOPSIS
Stops and removes BackupAgent. Identity and its saved backend address are preserved by default for reinstall.
.PARAMETER RemoveIdentity
Explicitly purges the agent identity store and the installation directory install.ps1 created (%ProgramFiles%\BackupAgent), so
nothing is left that install.ps1 counts as an existing installation. Alias: PurgeIdentity. Requires enrolling again.
Without it the directory stays: it holds the binaries that install.ps1 -BinaryDirectory .\bin reinstalls from.
.PARAMETER StoreDirectory
Identity store to purge. Defaults to the registered service's store, or %ProgramData%\BackupAgent.
.PARAMETER Instance
Removes the agent that install.ps1 -Instance NAME installed (service BackupAgent-NAME and its directories) instead of the default one.
#>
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
            # Everything the agent itself writes here: the identity, the mTLS client certificate and its DPAPI password (and their atomic-write temporaries), the journal folder.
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

# The directory install.ps1 moves the package into; same checks as its replace flow: refuse reparse points, nothing is removed if one is found.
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

# Validate all purge targets before stopping/removing the service.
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
    # Only a Backup Operators membership the installer added (-EnableVss) is removed, and before the service key (and its marker) disappears.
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
        # A shell whose current directory is inside it would keep Windows from removing the directory itself.
        $here = (Get-Location).ProviderPath
        if ($here.Equals($InstallDirectory, [StringComparison]::OrdinalIgnoreCase) -or $here.StartsWith($InstallDirectory + '\', [StringComparison]::OrdinalIgnoreCase)) { Set-Location -LiteralPath ([IO.Path]::GetDirectoryName($InstallDirectory)) }
        Remove-Item -LiteralPath $InstallDirectory -Recurse -Force
    }
    Write-Host "$ServiceName removed. Identity explicitly purged; a new enrollment token is required."
}
else {
    Write-Host "$ServiceName removed. Identity and saved backend address preserved for reinstall. Use -RemoveIdentity (alias -PurgeIdentity) only to explicitly erase enrollment."
}
