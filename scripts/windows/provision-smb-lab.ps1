$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$name = 'bp-smb-lab'
$folder = 'C:\bp-smb-lab'
$secret = [Console]::In.ReadLine()
if ([string]::IsNullOrEmpty($secret)) { throw 'The account password was not supplied on standard input.' }
$password = ConvertTo-SecureString $secret -AsPlainText -Force

if (Get-LocalUser -Name $name -ErrorAction SilentlyContinue) {
    Set-LocalUser -Name $name -Password $password
    Enable-LocalUser -Name $name
} else {
    New-LocalUser -Name $name -Password $password -PasswordNeverExpires -UserMayNotChangePassword -Description 'Lab SMB backup account' | Out-Null
}
$account = "$env:COMPUTERNAME\$name"
$sid = (Get-LocalUser -Name $name).SID

$policy = Join-Path $env:TEMP "bp-rights-$([Guid]::NewGuid().ToString('N'))"
try {
    secedit /export /cfg "$policy.inf" /areas USER_RIGHTS | Out-Null
    $lines = [Collections.Generic.List[string]](Get-Content "$policy.inf")
    foreach ($right in 'SeDenyInteractiveLogonRight', 'SeDenyRemoteInteractiveLogonRight', 'SeDenyBatchLogonRight', 'SeDenyServiceLogonRight') {
        $at = -1
        for ($i = 0; $i -lt $lines.Count; $i++) { if ($lines[$i] -like "$right *") { $at = $i } }
        if ($at -lt 0) { $lines.Insert($lines.IndexOf('[Privilege Rights]') + 1, "$right = *$($sid.Value)") }
        elseif ($lines[$at] -notlike "*$($sid.Value)*" -and $lines[$at] -notmatch "[=,]$name(,|`$)") { $lines[$at] += ",*$($sid.Value)" }
    }
    Set-Content "$policy.inf" $lines -Encoding Unicode
    secedit /configure /db "$policy.sdb" /cfg "$policy.inf" /areas USER_RIGHTS | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "secedit failed with exit code $LASTEXITCODE." }
} finally {
    Remove-Item "$policy.*" -Force -ErrorAction SilentlyContinue
}

New-Item -ItemType Directory -Force $folder | Out-Null
icacls $folder /inheritance:r /grant:r '*S-1-5-18:(OI)(CI)F' '*S-1-5-32-544:(OI)(CI)F' "*$($sid.Value):(OI)(CI)M" | Out-Null
if ($LASTEXITCODE -ne 0) { throw "icacls failed with exit code $LASTEXITCODE." }

if (Test-Path -LiteralPath "$folder\tenants") { Remove-Item -LiteralPath "$folder\tenants" -Recurse -Force }

if (-not (Get-SmbShare -Name $name -ErrorAction SilentlyContinue)) {
    New-SmbShare -Name $name -Path $folder -ChangeAccess $account -EncryptData $true | Out-Null
}
Set-SmbShare -Name $name -EncryptData $true -Force
Enable-NetFirewallRule -Name 'FPS-SMB-In-TCP'

$groups = @(Get-LocalGroup | Where-Object { @(Get-LocalGroupMember -Group $_ -ErrorAction SilentlyContinue | Where-Object { $_.SID -eq $sid }).Count -gt 0 } | ForEach-Object Name)
$share = Get-SmbShare -Name $name
[pscustomobject]@{
    groups = $groups
    shareAccess = @(Get-SmbShareAccess -Name $name | ForEach-Object { "$($_.AccountName.Split('\')[-1]):$($_.AccessControlType):$($_.AccessRight)" })
    encrypted = [bool]$share.EncryptData
    otherShares = @(Get-SmbShare | Where-Object { $_.Name -ne $name -and $_.Name -ne 'IPC$' } | ForEach-Object Name)
    system = (Get-CimInstance Win32_OperatingSystem).Caption
} | ConvertTo-Json -Compress
