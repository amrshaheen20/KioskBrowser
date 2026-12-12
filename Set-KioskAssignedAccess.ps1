<#
 Sets Windows "Assigned Access" (single-app kiosk) so a standard user signs in straight into
 Kiosk Browser. No Shell Launcher needed. Run in an elevated PowerShell.

   .\Set-KioskAssignedAccess.ps1 -UserName Kiosk      # create the user if missing, then apply
   .\Set-KioskAssignedAccess.ps1 -Remove              # remove the kiosk configuration

 Needs Windows 11 21H2 or newer, edition Pro / Enterprise / Education.
#>
param(
    [string]$UserName = 'Kiosk',
    [string]$InstallDir = $PSScriptRoot,
    [switch]$Remove,
    # Internal: the script re-runs itself as SYSTEM, which the Assigned Access WMI bridge requires.
    [switch]$Apply,
    [string]$ConfigFile
)

$ErrorActionPreference = 'Stop'
$dataDir = Join-Path $env:ProgramData 'KioskBrowser'
$resultFile = Join-Path $dataDir 'assigned-access.result'

if ($Apply) {
    # ---- running as SYSTEM ----
    try {
        Add-Type -AssemblyName System.Web
        $obj = Get-CimInstance -Namespace 'root\cimv2\mdm\dmmap' -ClassName 'MDM_AssignedAccess'
        if ($ConfigFile) {
            $xml = Get-Content -Raw -LiteralPath $ConfigFile
            $obj.Configuration = [System.Web.HttpUtility]::HtmlEncode($xml)
        } else {
            $obj.Configuration = $null
        }
        Set-CimInstance -CimInstance $obj
        Set-Content -LiteralPath $resultFile -Value 'OK'
    } catch {
        Set-Content -LiteralPath $resultFile -Value ('ERROR: ' + $_.Exception.Message)
    }
    return
}

# ---- running as the administrator ----
$identity = [Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()
if (-not $identity.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw 'Run this script in an elevated PowerShell (Run as administrator).'
}

New-Item -ItemType Directory -Force -Path $dataDir | Out-Null
$configPath = $null

if (-not $Remove) {
    $exe = Join-Path $InstallDir 'KioskBrowser.exe'
    if (-not (Test-Path -LiteralPath $exe)) { throw "KioskBrowser.exe not found in $InstallDir" }

    if (-not (Get-LocalUser -Name $UserName -ErrorAction SilentlyContinue)) {
        $password = Read-Host "Create local user '$UserName'. Enter a password (or leave empty for none)" -AsSecureString
        if ($password.Length -gt 0) {
            New-LocalUser -Name $UserName -Password $password -PasswordNeverExpires -AccountNeverExpires | Out-Null
        } else {
            New-LocalUser -Name $UserName -NoPassword -AccountNeverExpires | Out-Null
        }
        Add-LocalGroupMember -SID 'S-1-5-32-545' -Member $UserName   # Users (standard account)
    }

    $profileId = [guid]::NewGuid().ToString('B').ToUpper()
    $exeXml = [Security.SecurityElement]::Escape($exe)
    $userXml = [Security.SecurityElement]::Escape($UserName)
    $xml = @"
<?xml version="1.0" encoding="utf-8"?>
<AssignedAccessConfiguration xmlns="http://schemas.microsoft.com/AssignedAccess/2017/config" xmlns:v4="http://schemas.microsoft.com/AssignedAccess/2021/config">
  <Profiles>
    <Profile Id="$profileId">
      <KioskModeApp v4:ClassicAppPath="$exeXml" />
    </Profile>
  </Profiles>
  <Configs>
    <Config>
      <Account>$userXml</Account>
      <DefaultProfile Id="$profileId" />
    </Config>
  </Configs>
</AssignedAccessConfiguration>
"@
    $configPath = Join-Path $dataDir 'assigned-access.xml'
    Set-Content -LiteralPath $configPath -Value $xml -Encoding UTF8
}

if (Test-Path -LiteralPath $resultFile) { Remove-Item -LiteralPath $resultFile -Force }

$taskName = 'KioskAssignedAccess'
$taskArgs = "-NoProfile -ExecutionPolicy Bypass -File `"$PSCommandPath`" -Apply"
if ($configPath) { $taskArgs += " -ConfigFile `"$configPath`"" }
$action = New-ScheduledTaskAction -Execute 'powershell.exe' -Argument $taskArgs
$principal = New-ScheduledTaskPrincipal -UserId 'SYSTEM' -LogonType ServiceAccount -RunLevel Highest
Register-ScheduledTask -TaskName $taskName -Action $action -Principal $principal -Force | Out-Null

try {
    Start-ScheduledTask -TaskName $taskName
    $waited = 0
    while (-not (Test-Path -LiteralPath $resultFile) -and $waited -lt 60) {
        Start-Sleep -Seconds 1
        $waited++
    }
} finally {
    Unregister-ScheduledTask -TaskName $taskName -Confirm:$false -ErrorAction SilentlyContinue
}

$result = if (Test-Path -LiteralPath $resultFile) { (Get-Content -LiteralPath $resultFile -Raw).Trim() } else { 'ERROR: timed out' }
if ($result -eq 'OK') {
    if ($Remove) { Write-Host 'Kiosk configuration removed.' -ForegroundColor Green }
    else { Write-Host "Kiosk configured: '$UserName' now signs in directly to Kiosk Browser." -ForegroundColor Green }
} else {
    throw "Assigned Access was not applied. $result (needs Windows 11 21H2+ Pro/Enterprise/Education)"
}
