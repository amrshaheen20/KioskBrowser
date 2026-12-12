param(
    [Parameter(Mandatory=$true)][int]$ParentPid,
    [Parameter(Mandatory=$true)][string]$PackagePath,
    [Parameter(Mandatory=$true)][string]$InstallDirectory,
    [Parameter(Mandatory=$true)][string]$ExecutableName,
    [int]$WatchdogPid = 0,
    [string]$LaunchArguments = ''
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

function Write-UpdateLog([string]$Message) {
    try {
        $logDir = Join-Path $env:LOCALAPPDATA 'KioskBrowser\Updates'
        New-Item -ItemType Directory -Force -Path $logDir | Out-Null
        Add-Content -LiteralPath (Join-Path $logDir 'updater.log') -Value "[$(Get-Date -Format o)] $Message"
    } catch { }
}

function Start-Browser {
    $startArgs = @{ FilePath = (Join-Path $InstallDirectory $ExecutableName); WorkingDirectory = $InstallDirectory }
    if ($LaunchArguments) { $startArgs.ArgumentList = $LaunchArguments }
    Start-Process @startArgs
}

$stage = Join-Path $env:TEMP ('KioskStage_' + [guid]::NewGuid().ToString('N'))
$backup = Join-Path (Join-Path $env:LOCALAPPDATA 'KioskBrowser\UpdateBackups') (Get-Date -Format 'yyyyMMdd_HHmmss_fff')
$committed = $false

try {
    Write-UpdateLog 'Updater started.'
    $deadline = (Get-Date).AddMinutes(3)
    $waitIds = @($ParentPid) + @(if ($WatchdogPid -gt 0) { $WatchdogPid })
    foreach ($id in $waitIds) {
        while ((Get-Process -Id $id -ErrorAction SilentlyContinue) -and (Get-Date) -lt $deadline) {
            Start-Sleep -Milliseconds 500
        }
        if (Get-Process -Id $id -ErrorAction SilentlyContinue) {
            throw 'The browser (or its watchdog) did not exit in time.'
        }
    }

    if (!(Test-Path -LiteralPath $PackagePath -PathType Leaf)) { throw 'Update package not found.' }
    if (!(Test-Path -LiteralPath $InstallDirectory -PathType Container)) { throw 'Install directory not found.' }

    New-Item -ItemType Directory -Force -Path $stage, $backup | Out-Null
    Expand-Archive -LiteralPath $PackagePath -DestinationPath $stage -Force

    $newExe = Join-Path $stage $ExecutableName
    if (!(Test-Path -LiteralPath $newExe -PathType Leaf)) {
        throw "The package does not contain $ExecutableName at its root."
    }

    # Back up the current installation before changing anything.
    Get-ChildItem -LiteralPath $InstallDirectory -Force | ForEach-Object {
        Copy-Item -LiteralPath $_.FullName -Destination $backup -Recurse -Force
    }

    # Overlay application files. User settings are deliberately preserved.
    Get-ChildItem -LiteralPath $stage -Force | Where-Object { $_.Name -notin @('browser-settings.json', 'update-config.json') } | ForEach-Object {
        Copy-Item -LiteralPath $_.FullName -Destination $InstallDirectory -Recurse -Force
    }

    if (!(Test-Path -LiteralPath (Join-Path $InstallDirectory $ExecutableName) -PathType Leaf)) {
        throw 'The executable is missing after installation.'
    }

    $committed = $true
    Write-UpdateLog 'Update installed successfully.'
    Start-Browser
}
catch {
    Write-UpdateLog ("Update failed: " + $_.Exception.Message)
    if (Test-Path -LiteralPath $backup -PathType Container) {
        try {
            Get-ChildItem -LiteralPath $backup -Force | ForEach-Object {
                Copy-Item -LiteralPath $_.FullName -Destination $InstallDirectory -Recurse -Force
            }
            Write-UpdateLog 'Backup restoration attempted.'
        } catch { Write-UpdateLog ("Rollback failed: " + $_.Exception.Message) }
    }
    try {
        Add-Type -AssemblyName PresentationFramework
        [System.Windows.MessageBox]::Show(
            "تعذر تثبيت تحديث KioskBrowser.\n\n$($_.Exception.Message)\n\nيمكنك إعادة تشغيل المتصفح للمحاولة مرة أخرى.",
            'KioskBrowser Updater', 'OK', 'Error') | Out-Null
    } catch { }
    if (Test-Path -LiteralPath (Join-Path $InstallDirectory $ExecutableName)) {
        Start-Browser
    }
}
finally {
    Remove-Item -LiteralPath $stage -Recurse -Force -ErrorAction SilentlyContinue
    Remove-Item -LiteralPath $PackagePath -Force -ErrorAction SilentlyContinue
}
