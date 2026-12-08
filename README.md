# CSCMasterPro

Automation for CSC shop work: read the customer's ID documents once (Aadhaar secure QR
+ local OCR), keep one customer profile, fill government portals from it (browser
extension + Playwright robots), and bill every job in **ReXL**.

First targets: Tamil Nadu e-Sevai certificates, PAN (new / correction), TN college
admission and exam applications.

- [docs/architecture.md](docs/architecture.md) - parts, modules, data flow, rules
- [docs/rexl-bridge.md](docs/rexl-bridge.md) - how jobs reach ReXL
- [docs/portals-tn.md](docs/portals-tn.md) - first portals and service types
- [docs/roadmap.md](docs/roadmap.md) - phases

## Layout

```
backend/    .NET 10 - CSCMasterPro.Domain / .Infrastructure / .Api (Clean Architecture)
frontend/   Flutter app (Windows desktop + web) - cscpro_app
extension/  Chrome/Edge extension (Manifest V3) - fills the open portal page
docs/       design
```

## Run (development)

One-time setup on the shop PC:

1. PostgreSQL running locally. Put the real connection string and a long random JWT key
   in `backend/src/CSCMasterPro.Api/appsettings.Local.json` (not committed):
   ```json
   {
     "ConnectionStrings": { "Default": "Host=localhost;Port=5432;Database=CSCMasterPro;Username=postgres;Password=..." },
     "Jwt": { "Key": "at-least-32-random-characters..." },
     "SeedAdmin": { "Phone": "9xxxxxxxxx", "Password": "..." }
   }
   ```
   The database and tables are created on first start; the first login is the
   `SeedAdmin` phone/password (default `9943135008` / `Admin@123`, the password default only in
   Development). On a server there is no default: see `docs/deploy-vps.md` (`create-admin`).
2. OCR language files (English + Tamil):
   ```powershell
   powershell -ExecutionPolicy Bypass -File tools\get-tessdata.ps1
   ```
3. Optional: UIDAI's secure-QR public certificate, path in `Aadhaar:QrCertificatePath`,
   to verify the QR signature.
4. Back up `backend/src/CSCMasterPro.Api/data/keys` with the database: without those keys
   the stored ID images and Aadhaar numbers cannot be decrypted.

```powershell
cd backend; dotnet run --project src/CSCMasterPro.Api
```

```powershell
cd frontend/cscpro_app; flutter run -d windows
```

Extension: open `chrome://extensions`, turn on Developer mode, "Load unpacked", pick
the `extension/` folder.
