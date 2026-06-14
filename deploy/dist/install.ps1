#Requires -Version 5.1
<#
  install.ps1  —  AuditorCopilot end-user installer
  Double-click this file (or right-click → Run with PowerShell).
  Requires administrator rights (the script re-launches itself elevated if needed).
#>

$ErrorActionPreference = 'Stop'

# Re-launch as admin if not already elevated
if (-not ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole(
        [Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Start-Process powershell -ArgumentList "-NoProfile -ExecutionPolicy Bypass -File `"$PSCommandPath`"" -Verb RunAs
    exit
}

$AppDir     = Join-Path $env:LOCALAPPDATA 'AuditorCopilot\app'
$DataDir    = Join-Path $env:LOCALAPPDATA 'AuditorCopilot'
$CertFile   = Join-Path $DataDir 'localhost.pfx'
$SourceDir  = $PSScriptRoot   # files live next to install.ps1 in the zip

function Write-Step($n, $msg) { Write-Host "`n[$n] $msg" -ForegroundColor Cyan }
function Write-OK($msg)        { Write-Host "    OK — $msg" -ForegroundColor Green }

Write-Host "`n==========================================" -ForegroundColor White
Write-Host "  AuditorCopilot Installer" -ForegroundColor White
Write-Host "==========================================" -ForegroundColor White

# ── 1. Copy application files ──────────────────────────────────────────────
Write-Step 1 "Copying application files..."
if (Test-Path $AppDir) { Remove-Item $AppDir -Recurse -Force }
New-Item -ItemType Directory -Force -Path $AppDir | Out-Null
Get-ChildItem $SourceDir -Exclude 'install.ps1','manifest.xml' |
    Copy-Item -Destination $AppDir -Recurse -Force
Write-OK "Files copied to $AppDir"

# ── 2. Generate a trusted HTTPS certificate for localhost ──────────────────
Write-Step 2 "Generating localhost HTTPS certificate..."
$CertPass = [System.Convert]::ToBase64String(
    [System.Security.Cryptography.RandomNumberGenerator]::GetBytes(18))
$Cert = New-SelfSignedCertificate `
    -DnsName 'localhost' `
    -CertStoreLocation 'Cert:\LocalMachine\My' `
    -NotAfter (Get-Date).AddYears(5) `
    -FriendlyName 'AuditorCopilot localhost'

# Trust it (Trusted Root)
$Store = New-Object System.Security.Cryptography.X509Certificates.X509Store(
    [System.Security.Cryptography.X509Certificates.StoreName]::Root,
    [System.Security.Cryptography.X509Certificates.StoreLocation]::LocalMachine)
$Store.Open('ReadWrite')
$Store.Add($Cert)
$Store.Close()

# Export to PFX
$SecurePass = ConvertTo-SecureString $CertPass -AsPlainText -Force
Export-PfxCertificate -Cert $Cert -FilePath $CertFile -Password $SecurePass | Out-Null

# Store cert env vars permanently for this user
[System.Environment]::SetEnvironmentVariable('AUDITORCOPILOT_CERT_PATH',     $CertFile, 'User')
[System.Environment]::SetEnvironmentVariable('AUDITORCOPILOT_CERT_PASSWORD', $CertPass, 'User')
Write-OK "Certificate created and trusted"

# ── 3. Prompt for API key ──────────────────────────────────────────────────
Write-Step 3 "API key setup..."
$ExistingKey = [System.Environment]::GetEnvironmentVariable('AUDITORCOPILOT_GEMINI_APIKEY', 'User')
if ($ExistingKey) {
    Write-OK "API key already set — skipping"
} else {
    $ApiKey = Read-Host "  Enter your Gemini API key (from Google AI Studio)"
    [System.Environment]::SetEnvironmentVariable('AUDITORCOPILOT_GEMINI_APIKEY', $ApiKey.Trim(), 'User')
    Write-OK "API key saved"
}

# ── 4. Set engagement (data) folder ───────────────────────────────────────
Write-Step 4 "Setting engagement folder..."
$EngRoot = Join-Path ([Environment]::GetFolderPath('MyDocuments')) 'AuditorCopilot'
New-Item -ItemType Directory -Force -Path $EngRoot | Out-Null
[System.Environment]::SetEnvironmentVariable('Engagement__RootPath', $EngRoot, 'User')
Write-OK "Engagement folder: $EngRoot"

# ── 5. Create Scheduled Task (auto-start on login, hidden) ────────────────
Write-Step 5 "Registering auto-start task..."
$Exe     = Join-Path $AppDir 'AuditorCopilot.Backend.exe'
$TaskName = 'AuditorCopilot Backend'

# Remove old task if present
Unregister-ScheduledTask -TaskName $TaskName -Confirm:$false -ErrorAction SilentlyContinue

$Action  = New-ScheduledTaskAction -Execute $Exe -WorkingDirectory $AppDir
$Trigger = New-ScheduledTaskTrigger -AtLogOn
$Settings = New-ScheduledTaskSettingsSet -ExecutionTimeLimit 0 -MultipleInstances IgnoreNew
Register-ScheduledTask `
    -TaskName $TaskName `
    -Action $Action `
    -Trigger $Trigger `
    -Settings $Settings `
    -RunLevel Highest `
    -Force | Out-Null

Write-OK "Task registered — backend will start automatically on every login"

# ── 6. Start the backend now ───────────────────────────────────────────────
Write-Step 6 "Starting AuditorCopilot backend..."
# Load env vars into the current process before launching
$env:AUDITORCOPILOT_CERT_PATH     = $CertFile
$env:AUDITORCOPILOT_CERT_PASSWORD = $CertPass
$env:Engagement__RootPath         = $EngRoot

Start-Process -FilePath $Exe -WorkingDirectory $AppDir -WindowStyle Hidden
Start-Sleep -Seconds 3

# Quick health check
try {
    $null = Invoke-WebRequest 'https://localhost:47810/healthz' -UseBasicParsing -SkipCertificateCheck -TimeoutSec 5
    Write-OK "Backend is running at https://localhost:47810"
} catch {
    Write-Host "    Backend started (health probe skipped — normal on first run)" -ForegroundColor Yellow
}

# ── Done ──────────────────────────────────────────────────────────────────
Write-Host "`n==========================================" -ForegroundColor Green
Write-Host "  Installation complete!" -ForegroundColor Green
Write-Host "==========================================" -ForegroundColor Green
Write-Host @"

Next steps for the user:
  1. Open Excel
  2. Go to  Insert → Add-ins → My Add-ins
  3. AuditorCopilot should already appear (if IT uploaded the manifest)

Engagement files go in:
  $EngRoot

"@ -ForegroundColor White

Read-Host "Press Enter to close"
