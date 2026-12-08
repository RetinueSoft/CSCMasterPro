# Shop Agent

A small Windows tray program on each shop PC (`backend/src/CSCMasterPro.Agent`). It
connects **out** to the server over SignalR (`/hubs/agent`), so the shop PC needs no IIS,
open port or web server. The server sends it work over that connection.

What it does on the shop PC:

- **Upload**: when the operator clicks Upload in the web app, the agent opens the Windows
  "Open" dialog. It copies the picked file into its folder, reads it there (Aadhaar QR + OCR)
  and sends only the **path and the details read** to the server. The image never leaves the PC.
- **Folder**: `{images folder}/{2026-12-05_REV-101_3f2a9c1d}/aadhaar-front.jpg`. The folder is
  set on Config > Storage in the web app, or in the agent's Settings.
- **View**: Check & correct > *Open on this PC* shows the image in the agent's window
  (turn, zoom, Read again). Read again sends the new details to the server.
- **Remove**: removing an upload in the web app deletes the file on the PC.

Not moved yet: the e-Sevai robot still runs inside the API (next step). Copying the images to
the server after processing is planned later.

## Pairing (once per PC)

1. In the web app, as admin: **Config > Storage > Create agent key**, then copy the key.
2. Start the agent. On first start it asks for the server address, the key and the images
   folder. Later: tray icon > **Settings…**.
3. Config > Storage shows **Shop Agent connected - PC name**.

Settings are kept in `%LOCALAPPDATA%\CSCMasterPro\agent.json`.

## Running while developing

```powershell
dotnet run --project backend/src/CSCMasterPro.Agent
```

Server address: `http://localhost:5080`.

## Installing on a shop PC

`deploy/publish-agent.ps1` builds `dist/CSCMasterPro.Agent-<version>.zip`: a self-contained folder
with `CSCMasterPro.Agent.exe` and `tessdata`. Unzip it on the PC, pair it with the server address
(`https://csc.retinuesoft.com` on the VPS) and add a shortcut to the Windows Startup folder. No admin
rights, IIS or .NET install are needed. Steps: `docs/deploy-vps.md`, "Shop Agent on each shop PC".
