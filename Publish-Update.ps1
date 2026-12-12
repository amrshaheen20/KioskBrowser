<#
 Builds a release, writes update/latest.json with the right SHA-256 and download URL, and (with -Release)
 uploads the ZIP to GitHub Releases and pushes latest.json to the branch - all with the GitHub CLI (gh).

   .\Publish-Update.ps1 -Version 1.0.1            # build + latest.json only
   .\Publish-Update.ps1 -Version 1.0.1 -Release   # ... and publish (needs: gh auth login)

 The repository must be PUBLIC: the browser downloads latest.json from raw.githubusercontent.com
 without a token, so a private repository looks like "no update" (404).
#>
param(
    [Parameter(Mandatory = $true)][string]$Version,
    [string]$Notes = '',
    [switch]$Release,
    [ValidateSet('net8','net48')][string]$Framework = 'net8'   # must match the build installed on the devices
)

$ErrorActionPreference = 'Stop'
$project = Split-Path -Parent $MyInvocation.MyCommand.Path
$config = Get-Content -Raw -LiteralPath (Join-Path $project 'update-config.json') | ConvertFrom-Json
$owner = $config.Owner; $repo = $config.Repository; $branch = $config.Branch; $manifestPath = $config.ManifestPath

& (Join-Path $project 'Create-ReleasePackage.ps1') -Version $Version -Framework $Framework
$zipName = "KioskBrowser-$Framework-v$Version.zip"
$zip = Join-Path $project $zipName
$hash = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant()

$manifest = [ordered]@{
    version      = $Version
    downloadUrl  = "https://github.com/$owner/$repo/releases/download/v$Version/$zipName"
    sha256       = $hash
    releaseNotes = $Notes
}
$manifestFile = Join-Path $project $manifestPath
New-Item -ItemType Directory -Force -Path (Split-Path -Parent $manifestFile) | Out-Null
($manifest | ConvertTo-Json) | Set-Content -LiteralPath $manifestFile -Encoding UTF8
Write-Host "Wrote $manifestFile" -ForegroundColor Green
Write-Host ($manifest | ConvertTo-Json)

if (-not $Release) {
    Write-Host "Not published. Upload $zipName to a release named v$Version and commit $manifestPath to '$branch' (or re-run with -Release)." -ForegroundColor Yellow
    return
}

if (-not (Get-Command gh -ErrorAction SilentlyContinue)) { throw 'GitHub CLI (gh) is not installed. https://cli.github.com' }

# Upload the package first, so latest.json never points to a file that does not exist yet.
gh release create "v$Version" $zip --repo "$owner/$repo" --title "v$Version" --notes ($(if ($Notes) { $Notes } else { "Release $Version" }))
if ($LASTEXITCODE -ne 0) { throw 'gh release create failed.' }

$apiPath = "repos/$owner/$repo/contents/$manifestPath"
$sha = $null
$existing = gh api "$apiPath`?ref=$branch" 2>$null
if ($LASTEXITCODE -eq 0 -and $existing) { $sha = ($existing | ConvertFrom-Json).sha }
$body = @{
    message = "Release $Version"
    branch  = $branch
    content = [Convert]::ToBase64String([IO.File]::ReadAllBytes($manifestFile))
}
if ($sha) { $body.sha = $sha }
$body | ConvertTo-Json | gh api -X PUT $apiPath --input - | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'Publishing latest.json failed.' }

Write-Host "Published v$Version. Browsers older than $Version will update at their next start." -ForegroundColor Green
