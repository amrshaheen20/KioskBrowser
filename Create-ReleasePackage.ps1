<#
 .SYNOPSIS
  Builds a release ZIP of KioskBrowser.
 .PARAMETER Version
  Version number, e.g. 1.0.0
 .PARAMETER Framework
  net8   (default) .NET 8, self-contained: runs on any Windows 10/11 x64 with no runtime installed.
  net48  .NET Framework 4.8 (built into Windows 10/11): small package, needs only the WebView2 Runtime.
         Built with Visual Studio's MSBuild (the dotnet CLI cannot compile WPF XAML for net48 on new SDKs).
 .EXAMPLE
  .\Create-ReleasePackage.ps1 -Version 1.0.0
  .\Create-ReleasePackage.ps1 -Version 1.0.0 -Framework net48
#>
param(
    [Parameter(Mandatory=$true)][string]$Version,
    [ValidateSet('net8','net48')][string]$Framework = 'net8'
)
$ErrorActionPreference = 'Stop'

if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    throw 'dotnet SDK not found. Install the .NET 8 SDK (https://dotnet.microsoft.com/download).'
}

$project = Split-Path -Parent $MyInvocation.MyCommand.Path
$csproj  = Join-Path $project 'KioskBrowser.csproj'
$publish = Join-Path $project "publish-$Framework"
$zip     = Join-Path $project "KioskBrowser-$Framework-v$Version.zip"

if (Test-Path $publish) { Remove-Item $publish -Recurse -Force }
if (Test-Path $zip)     { Remove-Item $zip -Force }

# Old build output can confuse a multi-target restore.
foreach ($d in 'bin','obj') {
    $p = Join-Path $project $d
    if (Test-Path $p) { Remove-Item $p -Recurse -Force }
}

if ($Framework -eq 'net8') {
    dotnet publish $csproj -c Release -f net8.0-windows -r win-x64 --self-contained true `
        -p:PublishSingleFile=false -p:Version=$Version -o $publish
} else {
    # WPF markup compilation for .NET Framework fails under the "dotnet" CLI on newer SDKs
    # (MC1000: Could not find assembly 'System.Private.CoreLib'). Visual Studio's MSBuild
    # (full .NET Framework) does it correctly, so use that one.
    $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
    $msbuild = $null
    if (Test-Path $vswhere) {
        $msbuild = & $vswhere -latest -requires Microsoft.Component.MSBuild -find 'MSBuild\**\Bin\MSBuild.exe' | Select-Object -First 1
    }
    if (-not $msbuild) {
        throw 'Visual Studio (MSBuild) not found. The net48 package must be built with Visual Studio 2022+ (workload: .NET desktop development + .NET Framework 4.8 targeting pack).'
    }
    Write-Host "Using $msbuild"
    $outDir = $publish.TrimEnd('\') + '\'
    & $msbuild $csproj -restore -t:Build -p:Configuration=Release -p:TargetFramework=net48 `
        -p:Version=$Version -p:OutDir=$outDir -v:minimal -nologo
}
if ($LASTEXITCODE -ne 0) { throw "Build failed ($Framework)." }

$exe = Join-Path $publish 'KioskBrowser.exe'
if (-not (Test-Path $exe)) { throw "KioskBrowser.exe was not produced in $publish." }

Compress-Archive -Path (Join-Path $publish '*') -DestinationPath $zip -CompressionLevel Optimal
$hash = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant()
$size = [math]::Round((Get-Item $zip).Length / 1MB, 1)

Write-Host ''
Write-Host "Package: $zip ($size MB)"
Write-Host "SHA256:  $hash"
Write-Host 'Upload this ZIP to GitHub Releases, then put the link and the SHA256 in update/latest.json.'
