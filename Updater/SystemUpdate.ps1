<#
 Runs as SYSTEM through the scheduled task "KioskUpdate" (registered at install time), so a standard
 kiosk user can get updates without an administrator prompt.

 It takes NO input from the user: it reads update-config.json from the (admin-only) install folder,
 downloads the manifest and package itself and checks the SHA-256 before installing.
#>
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12

$installDir = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
$exeName = 'KioskBrowser.exe'
$exe = Join-Path $installDir $exeName
$work = Join-Path $installDir '_update'
$logFile = Join-Path $env:ProgramData 'KioskBrowser\system-update.log'

function Write-Log([string]$m) {
    try {
        New-Item -ItemType Directory -Force -Path (Split-Path $logFile) | Out-Null
        Add-Content -LiteralPath $logFile -Value "[$(Get-Date -Format o)] $m"
    } catch { }
}

function Start-Kiosk {
    try { Start-ScheduledTask -TaskName 'KioskStart' } catch { Write-Log ("Could not start the browser: " + $_.Exception.Message) }
}

$mutex = New-Object System.Threading.Mutex($false, 'Global\KioskSystemUpdate')
if (-not $mutex.WaitOne(0)) { return }   # already running

$backup = $null
$installing = $false
try {
    $cfg = Get-Content -Raw -LiteralPath (Join-Path $installDir 'update-config.json') | ConvertFrom-Json
    $manifestUrl = "https://raw.githubusercontent.com/$([uri]::EscapeDataString($cfg.Owner))/$([uri]::EscapeDataString($cfg.Repository))/$([uri]::EscapeDataString($cfg.Branch))/$($cfg.ManifestPath.TrimStart('/'))?_=$([DateTimeOffset]::UtcNow.ToUnixTimeSeconds())"
    $manifest = Invoke-RestMethod -Uri $manifestUrl -UseBasicParsing -TimeoutSec 30

    $latest = [version](($manifest.version -replace '^[vV]', '') )
    $current = [version](Get-Item -LiteralPath $exe).VersionInfo.FileVersion
    Write-Log "Installed $current, published $latest."
    if ($latest -le $current) { Write-Log 'Already up to date.'; return }

    $uri = [uri]$manifest.downloadUrl
    if ($uri.Scheme -ne 'https' -or $uri.Host -ne 'github.com') { throw 'Download URL must be an https://github.com address.' }
    if ($manifest.sha256 -notmatch '^[0-9a-fA-F]{64}$') { throw 'Invalid SHA-256 in the manifest.' }

    Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue
    New-Item -ItemType Directory -Force -Path $work | Out-Null
    $zip = Join-Path $work 'package.zip'
    Invoke-WebRequest -Uri $manifest.downloadUrl -OutFile $zip -UseBasicParsing -TimeoutSec 600

    if ((Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash -ne $manifest.sha256.ToUpper()) { throw 'SHA-256 mismatch; update rejected.' }

    $stage = Join-Path $work 'stage'
    Expand-Archive -LiteralPath $zip -DestinationPath $stage -Force
    if (-not (Test-Path -LiteralPath (Join-Path $stage $exeName))) { throw "The package has no $exeName at its root." }

    # The browser (and its watchdog) exit by themselves right after starting this task; make sure.
    $deadline = (Get-Date).AddSeconds(30)
    while ((Get-Process -Name 'KioskBrowser' -ErrorAction SilentlyContinue) -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 500 }
    Get-Process -Name 'KioskBrowser' -ErrorAction SilentlyContinue | Stop-Process -Force
    Start-Sleep -Seconds 1

    $backup = Join-Path $work 'backup'
    New-Item -ItemType Directory -Force -Path $backup | Out-Null
    Get-ChildItem -LiteralPath $installDir -Force | Where-Object { $_.Name -ne '_update' } | ForEach-Object {
        Copy-Item -LiteralPath $_.FullName -Destination $backup -Recurse -Force
    }

    $installing = $true
    Get-ChildItem -LiteralPath $stage -Force | Where-Object { $_.Name -notin @('browser-settings.json', 'update-config.json') } | ForEach-Object {
        Copy-Item -LiteralPath $_.FullName -Destination $installDir -Recurse -Force
    }
    $installing = $false
    Write-Log "Updated to $latest."
}
catch {
    Write-Log ("Update failed: " + $_.Exception.Message)
    if ($installing -and $backup -and (Test-Path -LiteralPath $backup)) {
        try {
            Get-ChildItem -LiteralPath $backup -Force | ForEach-Object { Copy-Item -LiteralPath $_.FullName -Destination $installDir -Recurse -Force }
            Write-Log 'Rolled back.'
        } catch { Write-Log ("Rollback failed: " + $_.Exception.Message) }
    }
}
finally {
    Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue
    Start-Kiosk
    $mutex.ReleaseMutex()
}
