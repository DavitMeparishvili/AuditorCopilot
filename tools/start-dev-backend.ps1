$ErrorActionPreference = 'Stop'

$repo = Split-Path -Parent $PSScriptRoot
$backendDir = Join-Path $repo 'src\backend\AuditorCopilot.Backend'
$backendProject = Join-Path $backendDir 'AuditorCopilot.Backend.csproj'
$stateDir = Join-Path $repo '.dev-user'

if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    throw '.NET SDK 9 or later is required and dotnet was not found on PATH.'
}

New-Item -ItemType Directory -Path $stateDir -Force | Out-Null
$env:AC_PORT_TOKEN_FILE = Join-Path $stateDir 'session.json'
$env:AUDITORCOPILOT_ALLOW_INSECURE_HTTP = '1'
$env:ASPNETCORE_ENVIRONMENT = 'Development'
$env:Logging__EventLog__LogLevel__Default = 'None'

$engagement = Join-Path $repo 'tests\fixtures\golden'
$auditDb = Join-Path $stateDir 'audit.db'
$registry = Join-Path $stateDir 'engagements.json'

Set-Location $backendDir
dotnet run --project $backendProject --no-launch-profile -- `
    "--Engagement:RootPath=$engagement" `
    "--Audit:DbPath=$auditDb" `
    "--Engagements:RegistryPath=$registry"
