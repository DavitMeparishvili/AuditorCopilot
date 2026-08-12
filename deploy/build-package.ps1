#Requires -Version 5.1
<#
  build-package.ps1
  Legacy development package for the backend + Excel add-in only.
  This is not the Phase 7 signed product installer and does not package the Electron hub.
  Requirements: Node.js, npm, .NET 9 SDK.
#>

$ErrorActionPreference = 'Stop'
$Root  = Split-Path $PSScriptRoot -Parent
$Dist  = Join-Path $PSScriptRoot 'dist'

Write-Host "`n=== AuditorCopilot - legacy development package ===" -ForegroundColor Cyan
Write-Warning "This package is unsigned, Windows-only, and excludes the Electron hub. Do not distribute it as a production release."

# 1. Build the Excel add-in (outputs to wwwroot)
Write-Host "`n[1/3] Building Excel add-in..." -ForegroundColor Yellow
Push-Location (Join-Path $Root 'src\addin')
npm ci --prefer-offline
npm run build
Pop-Location

# 2. Publish backend as self-contained Windows exe
Write-Host "`n[2/3] Publishing backend (self-contained win-x64)..." -ForegroundColor Yellow
$BackendProj = Join-Path $Root 'src\backend\AuditorCopilot.Backend\AuditorCopilot.Backend.csproj'
if (Test-Path $Dist) { Remove-Item $Dist -Recurse -Force }
dotnet publish $BackendProj `
    -c Release `
    -r win-x64 `
    --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -o $Dist

# 3. Copy installer and manifest alongside the exe
Write-Host "`n[3/3] Copying installer and manifest..." -ForegroundColor Yellow
Copy-Item (Join-Path $PSScriptRoot 'install.ps1')   (Join-Path $Dist 'install.ps1')   -Force
Copy-Item (Join-Path $Root 'src\addin\manifest.xml') (Join-Path $Dist 'manifest.xml') -Force

# Zip it up
$Zip = Join-Path $PSScriptRoot 'AuditorCopilot.zip'
if (Test-Path $Zip) { Remove-Item $Zip -Force }
Compress-Archive -Path "$Dist\*" -DestinationPath $Zip

Write-Host "`nDone.  Package: $Zip" -ForegroundColor Green
Write-Host "Development artifact only. Phase 7 must replace this with the signed cross-platform installer."
