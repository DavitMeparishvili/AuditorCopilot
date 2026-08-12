# Windows development startup

The repository includes ready-made PowerShell launchers for the backend and Electron hub. They keep
local session tokens, the audit database, the engagement registry, and the Electron profile under
`.dev-user/`, which is ignored by Git. Run both processes as the same Windows account so DPAPI can
store and retrieve provider API keys.

## Requirements

- .NET SDK 9 or later
- Node.js 20.9 or later and npm 10 or later
- PowerShell 5.1 or later

## First-time setup

Run this once from PowerShell. It restores backend packages, installs both JavaScript workspaces, and
builds the add-in and hub:

```powershell
cd C:\Users\mefar\repos\AuditorCopilot; dotnet restore .\AuditorCopilot.sln; cd .\src\addin; npm ci; npm run build; cd ..\hub; npm ci; npm run build
```

## Start the backend

Open PowerShell terminal 1 and run this single command:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File C:\Users\mefar\repos\AuditorCopilot\tools\start-dev-backend.ps1
```

Wait for `Now listening on: http://localhost:47810`. Check it from another terminal with:

```powershell
Invoke-RestMethod http://127.0.0.1:47810/healthz
```

The launcher uses token-authenticated localhost HTTP because it is intended for local development on
machines where the ASP.NET HTTPS certificate store is unavailable. Packaged/default operation remains
HTTPS. It seeds the `tests/fixtures/golden` engagement and stores runtime state in `.dev-user/`.

## Start the Electron hub

Keep terminal 1 open. Open PowerShell terminal 2 and run:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File C:\Users\mefar\repos\AuditorCopilot\tools\start-dev-hub.ps1
```

The hub launcher uses the same session file and supplies Windows GPU flags for machines where
Chromium's GPU process cannot start. Closing the window does not stop the backend. Run the same command
again to reopen the hub; the existing tray process recreates the window.

## Configure AI

In the hub's **Model & Keys** section, paste the provider key and select **Save**. The field is
write-only and the backend stores the secret with Windows DPAPI. Never commit a key, put one in this
document, or paste one into chat or issue trackers. Revoke any exposed key immediately.

The Backend dot can be green while the AI dot is red. That means local features are available but the
provider key is missing, invalid, rate-limited, or unreachable.

## Rebuild after UI changes

```powershell
cd C:\Users\mefar\repos\AuditorCopilot\src\addin; npm run build; cd ..\hub; npm run build
```

Press `Ctrl+R` in the open hub to load a rebuilt renderer.

## Playwright smoke test

Keep the backend running and fully exit the interactive hub first, then run:

```powershell
cd C:\Users\mefar\repos\AuditorCopilot\src\hub; $env:AC_PORT_TOKEN_FILE='C:\Users\mefar\repos\AuditorCopilot\.dev-user\session.json'; $env:AC_USER_DATA_DIR='C:\Users\mefar\repos\AuditorCopilot\.dev-user\electron-playwright'; $env:AUDITORCOPILOT_ALLOW_INSECURE_HTTP='1'; npm run test:e2e
```

Expected output includes:

```json
{"title":"AuditorCopilot","panes":3,"inputVisible":true,"backendOnline":true,"paletteVisible":true}
```

## Stop the applications

- Press `Ctrl+C` in the hub terminal to stop Electron while leaving the backend available.
- Press `Ctrl+C` in the backend terminal to stop the backend.
- The hub tray command **Quit Auditor Copilot (stop agent)** stops both intentionally.

## Troubleshooting

### `AC_BACKEND_START_TIMEOUT`

Start the backend first and wait for port 47810 before starting the hub. Both launchers must run as the
same Windows user so the hub can read `.dev-user/session.json`.

### `e_sqlite3` was not found

Use `tools/start-dev-backend.ps1` instead of manually composing a long `PATH` command. If the error
persists, restore and build the solution again:

```powershell
cd C:\Users\mefar\repos\AuditorCopilot; dotnet restore .\AuditorCopilot.sln; dotnet build .\AuditorCopilot.sln
```

### The hub closes but will not reopen

Use the current launcher/build and run `tools/start-dev-hub.ps1` again. Current code recreates a closed
window in the existing single-instance tray process.
