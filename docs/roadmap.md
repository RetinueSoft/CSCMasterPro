# Roadmap

Each phase ends with something the shop can use.

## Phase 1 - Read once, keep forever  (built; not yet tried on real cards)
- [x] Backend skeleton, PostgreSQL, login (JWT).
- [x] Upload image -> QR (secure + old XML Aadhaar QR) -> local Tesseract OCR (eng + tam)
      -> parsers for Aadhaar text, PAN, voter ID, TN ration card. Handheld QR scanner input.
- [x] Review screen in the Flutter app: values from several documents merged, source and
      confidence shown, unclear values highlighted; save to the profile with field sources.
- [x] Aadhaar masked; full number encrypted, reveal needs a reason and is logged;
      ID images encrypted, deleted after the retention period.
- [ ] Tune the parsers on real card photos (layouts vary; Tamil OCR accuracy).
- [ ] PDF input (password-protected e-Aadhaar), camera capture, family links.

## Phase 2 - Jobs and billing
- Service types, jobs, status flow, fees, application numbers.
- ReXL bridge with outbox (party, sales invoice, govt fee expense) - after the ReXL
  contract is agreed (see rexl-bridge.md).

## Phase 3 - Browser extension
- Manifest V3 extension: match page -> fill from profile -> highlight unfilled.
- Record mode to capture field maps from live portals.
- First maps: e-Sevai community, income, nativity certificates.

## Phase 4 - Robots
- Playwright flows for the most used services (start with PAN 49A and e-Sevai
  community certificate), pausing for CAPTCHA, OTP and final submit.

## Phase 5 - College and exams
- Mark sheet parsing, education history in the profile.
- Field maps / robots for TN UG admission, TNEA, TNPSC.
