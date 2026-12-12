# Run this script as Administrator from the KioskBrowser install folder.
$ErrorActionPreference = 'Stop'
$settingsPath = Join-Path $PSScriptRoot 'browser-settings.json'

if (-not (Test-Path -LiteralPath $settingsPath)) {
    throw "Settings file not found: $settingsPath"
}

$securePin = Read-Host 'Enter a new administrator PIN (4-12 digits)' -AsSecureString
$bstr = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($securePin)
try {
    $pin = [Runtime.InteropServices.Marshal]::PtrToStringBSTR($bstr)
}
finally {
    [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($bstr)
}

if ($pin -notmatch '^\d{4,12}$') {
    throw 'PIN must contain 4 to 12 digits.'
}

$salt = New-Object byte[] 16
$rng = [Security.Cryptography.RandomNumberGenerator]::Create()
$rng.GetBytes($salt)
$rng.Dispose()
$derive = [Security.Cryptography.Rfc2898DeriveBytes]::new(
    $pin,
    $salt,
    210000,
    [Security.Cryptography.HashAlgorithmName]::SHA256
)
try {
    $hash = $derive.GetBytes(32)
}
finally {
    $derive.Dispose()
}

$config = Get-Content -LiteralPath $settingsPath -Raw | ConvertFrom-Json
$config | Add-Member -NotePropertyName ClosePasswordSalt -NotePropertyValue ([Convert]::ToBase64String($salt)) -Force
$config | Add-Member -NotePropertyName ClosePasswordHash -NotePropertyValue ([Convert]::ToBase64String($hash)) -Force
$config | ConvertTo-Json -Depth 20 | Set-Content -LiteralPath $settingsPath -Encoding UTF8

$pin = $null
$securePin.Dispose()
Write-Host 'Administrator PIN saved as a PBKDF2-SHA256 hash.' -ForegroundColor Green
