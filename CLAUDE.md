# CSCMasterPro - notes for Claude

Backend: .NET 10 (`backend/`). Frontend: Flutter (`frontend/cscpro_app/`). Extension:
`extension/` (Manifest V3, plain JS). Read `docs/architecture.md` before changing
anything.

Sibling repos follow the same patterns: `../IDManageraNew` (Clean Architecture,
`OperationResult`, Flutter layers) and `../ReXL` (accounting; the bridge target).

## Hard rules

- Never solve or bypass CAPTCHAs, never read OTPs, never auto-press the final
  Submit/Pay on a government portal. Automation pauses for the operator there.
- ID images and Aadhaar data stay on the shop PC: no cloud OCR or upload.
- Store Aadhaar numbers masked; the full number only in the encrypted column, with
  each use logged.
- Portal passwords and bank account numbers (Config page, `SettingsService`) are
  write-only: saved encrypted, never returned by any endpoint. Only the portal robot
  reads a password, via `GetPortalCredentialsAsync`, which audits each read. Card
  numbers, CVV, bank login passwords and OTPs are never stored.
- Portal field selectors come from recorded field maps (data), never guessed in code.
- Business logic only in `CSCMasterPro.Infrastructure` services; endpoints stay thin and
  map `OperationResult` to HTTP status codes.
- Everything sent to ReXL goes through the `RexlOutbox`, never a direct call from a
  service.
