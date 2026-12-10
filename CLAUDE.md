# CSCMasterPro - notes for Claude

Backend: .NET 10 (`backend/`). Frontend: Flutter (`frontend/cscpro_app/`). Extension:
`extension/` (Manifest V3, plain JS). Read `docs/architecture.md` before changing
anything.

Sibling repos follow the same patterns: `../IDManageraNew` (Clean Architecture,
`OperationResult`, Flutter layers) and `../ReXL` (accounting; the bridge target).

## Hard rules

- Never solve or bypass CAPTCHAs, never read OTPs (from SMS or anywhere), never
  auto-press the final Submit/Register/Pay on a government portal. Automation pauses for
  the operator there. The operator types CAPTCHAs and OTPs into the app, and the robot
  types them in. The robot presses a final button only when the operator presses the
  matching button in the app, never on its own (decided 2026-12-05). For CAN
  registration that button is "Confirm OTP and Register": the operator has checked the
  details, typed the citizen's OTP and pressed it. For a service's application form (e.g.
  REV-101) it is "Fill and Submit on e-Sevai", pressed after checking the form in the app.
  For the document upload page it is "Upload and go to payment", pressed after the operator checked each prepared picture is readable: the robot uploads and opens e-Sevai's payment page. Payment is "Pay by Cash on e-Sevai"
  (decided 2026-12-08), pressed after the operator saw the fee: the robot picks Cash, ticks the
  terms and presses Make Payment, then brings e-Sevai's result page back to print. Never on its own.
- ID images and Aadhaar data stay on the shop PC: no cloud OCR or upload.
- Exception (decided by the shop 2026-12-10): our own server (VPS) keeps a compressed copy of every
  application upload (`ImageTools.ServerCopy`); the full picture is kept in the Shop Agent's folder on a
  shop PC. The server also reads (OCR / QR) the application uploads the browser sends it. Print pictures
  are not kept on the server. Nothing goes to any third party; never widen this.
- Exception (decided by the shop 2026-12-08): English-to-Tamil typing in Tamil boxes sends only
  the word being typed (English letters, no digits) through our server to Google Input Tools
  (`TamilTypingService`). Nothing read from ID cards is sent; never widen this.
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
