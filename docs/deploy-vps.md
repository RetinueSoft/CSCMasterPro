# Deploying CSCMasterPro on the VPS

The same way as IDManageraNew (`DEPLOY.md` there): Docker images built by GitHub Actions, pulled and
started on the RetinueSoft VPS by `deploy/update.sh`, behind the server's common Caddy from
**RetinueSoft/VpsSetup** (`/root/common`). The server never builds code.

> **The e-Sevai robot runs in the Shop Agent, on the shop PC** (Edge there), not on the server. Every
> shop PC needs the agent (with Microsoft Edge installed). See `docs/shop-agent.md`, "The e-Sevai robot".

## What runs where

Three containers, started together by `docker-compose.yml`:

| Container | What it is | Port (127.0.0.1 only) | Public (common Caddy) |
| --- | --- | --- | --- |
| `cscmasterpro-postgres` | PostgreSQL 16, database **CSCMasterPro** | 5437 | - |
| `cscmasterpro-api` | the .NET 10 API (runs the migrations and seeding at start) | 18188 | `https://<server>:8188` |
| `cscmasterpro-ui` | the Flutter web app, served by nginx | 18088 | `https://csc.retinuesoft.com`, `https://<server>:8088` |

The UI's nginx forwards `/api/` and `/hubs/` (the Shop Agent's SignalR WebSocket) to the API, so the
browser **and the Shop Agent** only need `https://csc.retinuesoft.com` (or `https://<server>:8088`). The web app is built with
`--dart-define=API_URL=origin`: it calls the API on the address it was opened from.

On each shop PC: a browser for the web app, and the **Shop Agent** tray program, which connects out to
the server and keeps the ID images on the PC (`docs/shop-agent.md`).

| File | What it is |
| --- | --- |
| `backend/Dockerfile` | API image (`ghcr.io/retinuesoft/cscmasterpro-api`) |
| `frontend/Dockerfile`, `frontend/nginx.conf` | web app image (`ghcr.io/retinuesoft/cscmasterpro-ui`) |
| `docker-compose.yml` | the three containers, volumes, settings |
| `.env.example` | the settings, copied to `/root/common/env/cscmasterpro.env` by `update.sh` |
| `deploy/update.sh` | install/update on the server (`/root/cscmasterpro/update.sh`) |
| `.github/workflows/docker-image.yml` | builds and pushes both images on every push to `release` |
| `.github/workflows/agent-installer.yml`, `deploy/build-agent-installer.ps1` | build the Shop Agent installer (`CSCMasterPro.Agent-Setup.exe`) on every agent change; the API image serves it on Config > Storage |
| `deploy/export-services.ps1` | writes this PC's service setup to `dist/service-setup.json` for the server |

**How updates flow:** merge into `release` → GitHub Actions builds `cscmasterpro-api` and
`cscmasterpro-ui` (tags `latest` and `sha-<commit>`) → on the server
`sudo /root/cscmasterpro/update.sh` pulls them and restarts.

## A fresh database: what the server starts with

The server has its **own** database, `CSCMasterPro`, in its own volume
(`cscmasterpro_cscmasterpro-postgres-data`). Nothing is copied from a shop PC or development machine:
no customers, applications, uploaded documents, audit history, portal passwords or bank details.

On the first start the API:

1. creates every table (Entity Framework migrations run at start-up);
2. seeds the reference data: the service settings and each service's questions and documents
   (`ServiceContentService.SeedAsync`, once per service, never overwriting later edits). The service
   list, portals and field catalogue are part of the code (`ServiceCatalog`, `PortalCatalog`);
3. creates **no login by itself**. The admin is created once with `create-admin` (below), which asks
   for the password; only its hash is stored. The password is never in the repository, in
   `docker-compose.yml` or in the settings file.

All services start **switched off**, with the starting questions and documents from the code. The
setup made on the shop PC (services switched on, edited questions and documents) is copied over in
step 4 below with `export-services` / `import-services`.

## Install (once)

### 1. VpsSetup (once, in that repository)

CSCMasterPro is registered in **RetinueSoft/VpsSetup**: its line in `apps.conf`, the Caddy site
`caddy/sites/cscmasterpro.caddy` (csc.retinuesoft.com, ports 8088/8188) and `PORTS.md`. The Caddy file
lives only there; change it there (a `feature/...` branch + pull request). Once: a DNS A record
`csc.retinuesoft.com` -> the server IP, and ports **8088 and 8188** (TCP) open in the VPS provider's firewall.

### 2. The images

Create the `release` branch in this repository and push it (`git push origin main:release`). The
**Docker images** workflow builds both images (GitHub → Actions; about 10 minutes, mostly the Flutter
SDK). The server pulls them with VpsSetup's GitHub token (`read:packages`).

### 3. On the server

```bash
sudo /root/common/setup.sh            # installs every app in apps.conf that is not installed yet
```

or by hand: `sudo /root/cscmasterpro/update.sh`. The first run creates
`/root/common/env/cscmasterpro.env` (with a random `JWT_KEY`), starts PostgreSQL, the API and the UI,
and then, because the database has no login yet, asks:

```
Password for admin 9943135008 (at least 8 characters):
Type it again:
Created the admin login 9943135008. Log in to the web app with it.
```

If it was not asked (for example `setup.sh` ran without a terminal), create the admin yourself:

```bash
app-compose cscmasterpro exec api dotnet CSCMasterPro.Api.dll create-admin
```

`create-admin` only works on a database with no logins; it never changes an existing one.
A forgotten or mistyped password is set again with
`app-compose cscmasterpro exec api dotnet CSCMasterPro.Api.dll set-password` (asks twice, at least
8 characters; `--phone 9xxxxxxxxx` for another login). Another
phone: `... create-admin --phone 9xxxxxxxxx` or `SEED_ADMIN_PHONE` in the settings file.

### 4. Copy the service setup from the shop PC

On the shop PC (the one whose Config > Services is set up), from the repository:

```powershell
powershell -ExecutionPolicy Bypass -File deploy\export-services.ps1
```

This writes `dist\service-setup.json`: for every service, whether it is on, whether it was checked,
and its questions and documents. Nothing else is in it (no customers, applications, logins, portal
passwords or bank details). Copy it to the server and import it:

```powershell
scp dist\service-setup.json root@<server-ip>:/root/cscmasterpro/
```

```bash
app-compose cscmasterpro exec -T api dotnet CSCMasterPro.Api.dll import-services < /root/cscmasterpro/service-setup.json
rm /root/cscmasterpro/service-setup.json
```

It prints `Imported 23 service(s); switched on: ...`. Run it after `create-admin` (the import is
recorded in the audit log under the admin). Every service in the file replaces the server's setup for
that service; it checks every service first and changes nothing if any of them is invalid. Repeat it
whenever the setup on the shop PC changes, or edit it directly on the server's Config > Services.

### 5. First login

Open `https://csc.retinuesoft.com` (or `https://<server-ip>:8088`), log in as `9943135008`, then on the **Config** page:

- **Portal logins**: the e-Sevai / portal logins and passwords (stored encrypted, never shown again).
- **Payment accounts**: bank details (stored encrypted, write-only).
- **Services**: check the services copied in step 4.
- **Storage > Create agent key**: one key for the Shop Agent pairing (next section).

## Shop Agent on each shop PC

The installer is built by GitHub on every change to the agent (`.github/workflows/agent-installer.yml`,
artifact **agent-installer** in the Actions run) and every server image carries the one for its commit.
Nothing to copy by hand.

**Download (admin):** web app > **Config > Storage > Install the agent on a shop PC > Download
installer**. It is `CSCMasterPro.Agent-Setup.exe`: one self-contained file (no .NET install, no admin
rights, the English + Tamil OCR files inside). It holds no server address or key.

**Installer key (admin):** Config > Storage > **Shop PCs > Add a shop PC** creates a key of its own for one PC and shows
the *installer key*, the server address and the key in one line, e.g. `https://csc.retinuesoft.com#Ab3…`. Copy it
and use it on that PC only; repeat for each PC. Each PC then has its own images folder and robot window, several
PCs work at once, and **Revoke** stops one PC without touching the others (`docs/shop-agent.md`, "Several shop PCs").
The older **Create agent key** makes one key shared by all PCs (creating a new one disconnects agents using the old
one); agents with it keep working. The web app needs no setting: it asks the agent on its own PC at
`http://127.0.0.1:47821/whoami`.

**On each shop PC:**

1. Run `CSCMasterPro.Agent-Setup.exe`. Windows may warn that it is unrecognised (the file is not code
   signed): **More info > Run anyway**.
2. Choose the **install folder** (default `%LOCALAPPDATA%\Programs\CSCMasterPro Agent`) and paste the
   **installer key**. Press **Install**.
3. It copies itself there as `CSCMasterPro.Agent.exe`, adds **CSCMasterPro Agent** to the Windows
   Startup folder (`shell:startup`) and the Start menu, adds an entry under Settings > Apps, and starts
   in the tray (next to the clock).
4. Config > Storage shows **Shop Agent connected - PC name**; set the **images folder** there.

The first start after installing takes a few seconds longer (it unpacks itself once).

| Situation | What to do |
| --- | --- |
| Agent closed (tray > Exit) or crashed | Start menu > **CSCMasterPro Agent** (or log off and on: it starts from the Startup folder) |
| Internet or server was down | nothing: a running agent reconnects by itself |
| Newer version | download the installer again and run it; leave the key empty to keep the connection. It closes the running agent, replaces it and starts the new one |
| New agent key | run the installer with the new installer key, or tray icon > **Settings…** and paste it there |
| Remove | Settings > Apps > **CSCMasterPro Agent** > Uninstall (application images are kept) |
| Scripted install | `CSCMasterPro.Agent-Setup.exe --install --quiet --key "<installer key>" [--folder "C:\..."]` |

Settings are in `%LOCALAPPDATA%\CSCMasterPro\agent.json`. The agent connects out over HTTPS (Caddy's
certificate for the server IP), so the shop PC needs no open port.

Building it on a PC instead (needs the .NET 10 SDK): `powershell -ExecutionPolicy Bypass -File
deploy\build-agent-installer.ps1` (add `-CopyToApi` to serve it from a locally running API).

## What does not run on the server yet

These are known gaps between "everything on the shop PC" and "server + Shop Agent". They need a
decision before shops depend on the server:

- **e-Sevai robot.** Not a gap any more: it runs inside the Shop Agent on the shop PC (Playwright against
  that PC's Edge); the container only sends it steps. If no agent is connected, or its PC has no Edge,
  the app says so (HTTP 409) instead of failing. The API image still carries the Playwright package
  (not used on the server); trimming it out is a later cleanup.
- **Uploads without the Shop Agent.** An upload made in the browser when no agent is connected goes to
  the API, i.e. to the server. On the VPS every shop PC must run the agent for uploads.
- **OCR on the server.** The image has no Tesseract language files; reading cards is done by the agent
  on the shop PC.
- **Browser extension.** `extension/` calls `http://localhost:5080` only; it needs the server address
  before it can be used with the VPS.

## Backups: database **and** keys

`/root/common/backup-db.sh cscmasterpro` backs up the database (3 times a day with the rest). The
encryption keys are **not** in the database: they are in the API's volume
(`cscmasterpro_cscmasterpro-api-data`, folder `keys/`). Without them the encrypted Aadhaar numbers,
portal passwords and bank details in a restored database cannot be read. On Linux these key files are
not encrypted at rest (Windows uses DPAPI): the volume is readable by root only; keep it that way.

Back up the keys once after the first start, and after any key change (keys are rotated every 90 days):

```bash
docker run --rm -v cscmasterpro_cscmasterpro-api-data:/d -v /root/common/backups:/b alpine \
  tar czf /b/cscmasterpro-keys-$(date +%F).tgz -C /d keys
```

Keep that file somewhere safe outside the server (it unlocks the data).

## Day-to-day

| Task | Command |
|---|---|
| Update to the newest version | `sudo /root/cscmasterpro/update.sh` |
| Back up first, then update | `sudo /root/cscmasterpro/update.sh --backup` |
| Roll back to an earlier build | `sudo /root/cscmasterpro/update.sh sha-1a2b3c4` (tags: GitHub → Packages → cscmasterpro-api) |
| Change a setting | `sudo nano /root/common/env/cscmasterpro.env`, then `sudo /root/cscmasterpro/update.sh` |
| Logs | `app-compose cscmasterpro logs -f api ui` |
| Is there a login? | `app-compose cscmasterpro exec api dotnet CSCMasterPro.Api.dll admin-status` |
| Copy the service setup again | on the PC `deploy\export-services.ps1`, then on the server `app-compose cscmasterpro exec -T api dotnet CSCMasterPro.Api.dll import-services < service-setup.json` |
| Save the server's service setup | `app-compose cscmasterpro exec -T api dotnet CSCMasterPro.Api.dll export-services > service-setup.json` |
| Back up the database now | `sudo /root/common/backup-db.sh cscmasterpro` |
| Restore a backup | `sudo /root/common/restore-db.sh cscmasterpro <file>` (replaces the database; needs the same keys) |

Keep the admin password safe: the app has no page yet to change a password or add operator logins,
and there is no command that changes an existing login (`create-admin` only works on an empty user
table).

## Settings (`/root/common/env/cscmasterpro.env`; shared ones in `/root/common/.env`)

| Variable | Needed | What it is |
| --- | --- | --- |
| `POSTGRES_PASSWORD` | yes | database password: in `/root/common/.env`, shared by all apps |
| `JWT_KEY` | yes | signs login tokens; `update.sh` generates one; changing it logs everyone out |
| `JWT_EXPIRY_MINUTES` | no | how long a login lasts (default `720`, one working day) |
| `SEED_ADMIN_PHONE` | no | phone of the first admin (default `9943135008`) |
| `STORAGE_RETENTION_DAYS` | no | days an application's files are kept after it is finished (default `90`) |
| `UI_HOST_PORT` / `API_HOST_PORT` / `POSTGRES_HOST_PORT` | no | ports on 127.0.0.1 (18088 / 18188 / 5437); keep equal to VpsSetup's `caddy/sites/cscmasterpro.caddy` |
| `POSTGRES_MEM_LIMIT` / `API_MEM_LIMIT` / `UI_MEM_LIMIT` | no | safety-net RAM limits (512m / 1g / 64m) |
| `POSTGRES_SHARED_BUFFERS` / `API_GC_CONSERVE_MEMORY` | no | memory tuning (128MB / 5), as in IDManageraNew |
| `TZ` | no | time zone of the API (default `Asia/Kolkata`) |
| `APP_IMAGE_TAG` | no | image tag in use; set by `update.sh` |

There is deliberately no admin-password setting. (`SeedAdmin__Password` is still read once at start if
it is set in the container's environment, for automated tests; do not put it in the settings file.)

## Trying the server build on a PC

With Docker Desktop, from the repository root, with a throw-away `.env` (never committed; `.env` is
ignored by git and Docker):

```powershell
@"
POSTGRES_PASSWORD=local-test-only
JWT_KEY=$(-join ((1..64) | ForEach-Object { '{0:x}' -f (Get-Random -Max 16) }))
"@ | Set-Content .env -Encoding ascii
docker compose build api ui
docker compose up -d --wait
docker compose exec api dotnet CSCMasterPro.Api.dll create-admin
Get-Content dist\service-setup.json -Raw | docker compose exec -T api dotnet CSCMasterPro.Api.dll import-services
```

Then open `http://localhost:18088`. `docker compose down -v` removes it again, database included.

Without Docker, the same checks with the .NET SDK and Flutter:

```powershell
dotnet publish backend/src/CSCMasterPro.Api -c Release -r linux-x64 --self-contained false -o publish-api
cd frontend/cscpro_app; flutter build web --release --dart-define=API_URL=origin
```

The publish output never contains `appsettings.Local.json` or the `data/` folder (excluded in
`CSCMasterPro.Api.csproj` and `.dockerignore`).
