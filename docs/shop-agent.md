# Shop Agent

A small Windows tray program on each shop PC (`backend/src/CSCMasterPro.Agent`). It
connects **out** to the server over SignalR (`/hubs/agent`), so the shop PC needs no IIS,
open port or web server. The server sends it work over that connection.

What it does on the shop PC:

- **Upload and Split a scanned page** (as Print works): the file is picked in the browser. The browser saves the
  full picture (or PDF) in this PC's agent folder (`POST http://127.0.0.1:47821/save`) and sends a compressed one to
  the server, which reads it (QR + OCR) and keeps a smaller copy (longer side 1600 px, JPEG 75). No agent running
  on that PC: the upload still works, and the server's copy is sent to a connected PC within about half a minute
  (`ShopCopyWorker`). Needs agent 0.2.6. Print pictures are saved in the folder and are not kept on the server.
- **Folder**: `{images folder}/{2026-12-05_REV-101_3f2a9c1d}/aadhaar-front.jpg`. The folder is
  set on Config > Storage in the web app, or in the agent's Settings.
- **View**: Check & correct > *Open on this PC* shows the image in the agent's window
  (turn, zoom, Read again). Read again sends the new details to the server.
- **Remove**: removing an upload in the web app deletes the file on the PC.

- **e-Sevai robot**: the robot that logs in to e-Sevai and fills its pages runs here (next section).

The server removes its copy after `Storage:RetentionDays` (90); the record and the file on the shop PC stay.
(The server's plain copy in its applications folder is not removed by retention.)

## The e-Sevai robot

The robot (Playwright against the PC's own **Microsoft Edge**, persistent profile in
`%LOCALAPPDATA%\CSCMasterProobot-profile`) runs inside the agent, so on the VPS the Edge window opens on the
shop PC. Edge must be installed (no browser is downloaded); the installer warns when it is missing.

**Who does what.** The server keeps every decision and business rule (`CanStepService`,
`ServiceFormService`, `PortalDocumentService`, `ApplicationService`; endpoints stay thin). They call
`IPortalRobot`; its server implementation `AgentPortalRobot` sends each robot step as a command over the
agent's SignalR connection (`Robot` call: `RobotCommand(name, args JSON)` -> `RobotReply(result JSON | error)`,
one request/response per step with a timeout: 20 s for status reads, 3 to 5 minutes for page steps).
The agent's `RobotCommandHost` runs the step with the same `PortalRobotService` code and local-page tests
as before and answers with the result (status, form fields, messages, CAN rows). Commands are listed in
`RobotProtocol.cs`; an agent that does not know a step says "update the agent".

**Portal passwords stay write-only.** `AgentPortalRobot.StartLoginAsync` reads the saved login through
`GetPortalCredentialsAsync` (audited, with the user) and sends it with that one login command over the
agent's connection (TLS on the VPS). The agent keeps it in memory only, to retype it after a wrong CAPTCHA; it
is never written to the PC and no endpoint returns it.

**Pictures.** The server keeps a compressed copy of each application upload (above), and the e-Sevai upload
and its preview are made from that copy. Other pictures passing through the server are:
the **CAPTCHA picture**, **e-Sevai screenshots** (See e-Sevai screen), the **payment result / receipt
picture** and e-Sevai's **self-declaration** download, all shown in the app. For a document the server has no
copy of (uploaded with an agent before 0.2.6, or the copy expired) it sends
only the e-Sevai document name, number and the **path** of each image the agent keeps; the agent joins, shrinks
and crops them on the PC (`PortalDocumentService.Prepare`) and uploads from there, and only reads files
inside its images folder. "Check picture" for such documents opens the prepared picture in the agent's
window on the PC (the web app is told so, HTTP 409) instead of sending it. Only images the server keeps
itself (encrypted copy) are sent down to the PC for the upload and, when previewed, back to the app. Photo
frame placing in the web app (needs the whole picture in the browser) therefore works only for
server-kept images; for agent-kept ones use the agent window.

**Status, Log in again, Show browser window.** Status, CAPTCHA, "Log in again" and "Show browser window"
are steps on the agent, per shop PC. The Hidden / Visible switch (Config > Services) is stored on that PC
(`robot-mode.txt` beside the profile) and used from the next login; the default is hidden, as before.

**When the robot cannot be reached** the app shows the reason (HTTP 409 with the message):
no agent connected ("start CSCMasterPro Agent ..."); agent older than 0.2 ("install the new agent from
Config > Storage"); no Edge on the PC (the agent reports it when it connects: `Config > Storage` status
gets `hasEdge`, `robot`; a login says "install Microsoft Edge on that PC"); the agent does not answer in time.

**Several PCs at once.** See "Several shop PCs" below: every robot step goes to the agent on the operator's own
PC, which has its own Edge profile, mode and login/CAPTCHA state, so two PCs work at the same time on different
applications. The server keeps no robot state; it lives in each agent. An application's robot session is on the
PC where the operator logged in to e-Sevai; continue it there (opening it on another PC starts a login there).

**Development.** Run the agent (`dotnet run --project backend/src/CSCMasterPro.Agent`) with the API as before.
With no agent, set `Robot__InProcess=true` for the API: it then runs the robot inside itself (needs Edge on
that PC), through the same command protocol. `docs/deploy-vps.md` Docker images never set it.

Tests: `RobotProtocolTests` (commands, errors, files, previews) and `PortalRobotTests` (local pages).

## Several shop PCs

The agent runs on any number of PCs at the same time. Each PC has **its own images folder, its own e-Sevai robot
window and profile**, and its own key (or all share the old key).

- **Agent id.** Every agent has an id (made at first start, kept in `agent.json`). With a per-PC key the server's
  id for that key is used instead (the agent stores it after connecting). The server tracks all online agents by
  id (`AgentConnections`), with their folder, version and Edge status.
- **Keys.** Config > Storage > **Shop PCs > Add a shop PC** creates a key of its own for that PC (name it, e.g.
  Counter 1); it is shown once as the installer key. **Revoke** stops that key at once and drops that agent;
  the other PCs are not touched. Rename changes the name shown. The **old shared key** (Create agent key) still
  works: its agents are "legacy", listed while online, told apart by their agent id (or PC name for an agent
  from before ids). Per-PC keys are recommended; revoke needs them.
- **This PC.** The web app finds the agent on the PC it runs on: the agent listens on **127.0.0.1:47821** (next free
  port up to 47825, this PC only) and answers `GET /whoami` with `{agentId, label, version}` (nothing secret) to
  the server's own web address only (plus localhost pages while the server is on localhost). The app sends that id
  as `X-Agent-Id` with every call. The server addresses **only that agent**, in the operator's shop: uploads (file
  dialog), "Open on this PC", delete, robot steps. No agent named, an unknown id or another shop's id reaches
  nobody ("No Shop Agent is connected on this PC"). There is no "any online agent".
- **Images.** Each stored upload remembers the agent that keeps it (`CustomerDocument.AgentId`). Viewing it from
  another PC is refused ("kept on another shop PC"); deleting it goes to the owning agent only. Uploads of images
  made before ids (no owner) behave as before.
- **Shops.** An agent belongs to a shop (`ShopAgent.ShopKey`, "main" until the app has shops; `CurrentAgent.ShopKey`
  is where the operator's shop will come from). This is the minimum for the future multi-shop VPS; users have no shop
  yet, so today all agents are in "main".
- **Not built:** a browser that is not on a shop PC (no local agent) cannot use agent features; an admin picking
  another PC's agent in the app is not offered. Migration `AgentRegistry` adds the `ShopAgents` table and
  `CustomerDocuments.AgentId`.

Tests: `AgentRegistryTests` (two agents online, a command for A never reaches B, revoked key, legacy key, no-agent).

## Pairing (once per PC)

1. In the web app, as admin: **Config > Storage > Shop PCs > Add a shop PC**, then copy the installer key
   (one per PC; the older **Create agent key** makes one key shared by all PCs).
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

An admin downloads `CSCMasterPro.Agent-Setup.exe` from **Config > Storage** (built by GitHub on every
agent change, `.github/workflows/agent-installer.yml`) and runs it on the PC: it asks for the install
folder and the installer key (`https://csc.retinuesoft.com#key` on the VPS, shown by Create agent key), then installs per user
(no admin rights), adds itself to the Startup folder and the Start menu, and starts in the tray. The
same exe is the agent: `Installer.cs` / `InstallForm.cs` run when its name contains "setup" (or with
`--install`); `--uninstall` is the Settings > Apps entry. Steps and relaunching:
`docs/deploy-vps.md`, "Shop Agent on each shop PC".
