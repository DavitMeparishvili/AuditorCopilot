$ErrorActionPreference = 'Stop'

$repo = Split-Path -Parent $PSScriptRoot
$hubDir = Join-Path $repo 'src\hub'
$electron = Join-Path $hubDir 'node_modules\electron\dist\electron.exe'
$sessionFile = Join-Path $repo '.dev-user\session.json'

if (-not (Test-Path -LiteralPath $sessionFile)) {
    throw "Backend session not found. Start tools\start-dev-backend.ps1 first."
}
if (-not (Test-Path -LiteralPath $electron)) {
    throw "Electron is not installed at $electron. Run npm ci in src\hub first."
}

try {
    $session = Get-Content -LiteralPath $sessionFile -Raw | ConvertFrom-Json
    Invoke-RestMethod "http://127.0.0.1:$($session.port)/healthz" -TimeoutSec 3 | Out-Null
}
catch {
    throw 'The backend is not reachable. Start tools\start-dev-backend.ps1 and wait for port 47810 first.'
}

$env:AC_PORT_TOKEN_FILE = $sessionFile
$env:AC_USER_DATA_DIR = Join-Path $repo '.dev-user\electron-profile'
$env:AUDITORCOPILOT_ALLOW_INSECURE_HTTP = '1'

Set-Location $hubDir
& $electron '.' `
    '--disable-gpu' `
    '--disable-gpu-compositing' `
    '--disable-software-rasterizer' `
    '--no-sandbox'
