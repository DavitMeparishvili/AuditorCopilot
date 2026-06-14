# Manual API-level test for the Auditor Copilot agent loop.
# Builds a chat request from the golden ledger, posts it to the running backend,
# and polls the audit log for the terminal state + any emitted proposals.
#
# Prereq: backend running  ->  dotnet run --project src/backend/AuditorCopilot.Backend
# Usage:  powershell -File tools/test-chat.ps1
#         powershell -File tools/test-chat.ps1 -Prompt "your own prompt"

param(
    [string]$Prompt = 'Compare this ledger selection against the bank statement file bank.csv and find every amount variance. Emit a proposal for each mismatched amount.'
)

$ErrorActionPreference = 'Stop'
$repo    = Split-Path $PSScriptRoot -Parent
$ledger  = Join-Path $repo 'tests/fixtures/golden/ledger.csv'
$session = Join-Path $env:LOCALAPPDATA 'AuditorCopilot\session.json'

if (-not (Test-Path $session)) {
    throw "Backend not running. Start it first: dotnet run --project src/backend/AuditorCopilot.Backend"
}

$token = (Get-Content $session -Raw | ConvertFrom-Json).token

# Build the selection (header row + all ledger rows) exactly as the add-in would capture it.
$rows   = Import-Csv $ledger
$values = New-Object System.Collections.ArrayList
[void]$values.Add(@('date','reference','vendor','amount'))
foreach ($r in $rows) { [void]$values.Add(@($r.date, $r.reference, $r.vendor, $r.amount)) }

$body = @{
    prompt    = $Prompt
    selection = @{
        workbook = 'demo.xlsx'; sheet = 'Recon'
        rangeA1  = "A1:D$($values.Count)"; hasHeaders = $true; values = $values
    }
} | ConvertTo-Json -Depth 6 -Compress

$tmp = Join-Path $env:TEMP 'ac_chat.json'
Set-Content -Path $tmp -Value $body -Encoding utf8

Write-Host "Posting run ($($values.Count) rows)..."
$resp = & curl.exe -sk -X POST "https://127.0.0.1:47810/api/audit/chat" `
    -H "Authorization: Bearer $token" -H "Content-Type: application/json" --data "@$tmp"
Write-Host "Response: $resp"

$rid = ($resp | ConvertFrom-Json).run_id
if ($rid) {
    Write-Host "Polling run $rid (Ctrl+C to stop)..."
    & python (Join-Path $PSScriptRoot 'wait_run.py') $rid
}
