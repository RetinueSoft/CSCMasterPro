# CSCMasterPro - Architecture

## 1. Goal

Remove most of the manual typing in a CSC (Common Service Centre) shop.

The operator scans or photographs the customer's documents **once**. The software
reads them and keeps the details as one customer profile. Every application after
that (certificate, PAN, college admission, exam) is filled from the profile, not
typed again. Each finished job is billed in **ReXL** automatically.

What the software never does:

- It never solves CAPTCHAs and never reads OTPs. The operator always types those on
  the portal. Each automation stops and waits for the operator at those steps.
- It never sends the customer's ID images or Aadhaar data to a cloud service. ID
  reading runs on the shop PC.
- It never submits a form or pays a fee by itself. The operator checks the filled
  form and presses Submit/Pay on the portal.

## 2. The parts

```
 +----------------------+        +-------------------------------+
 |  Flutter app         |  HTTP  |  CSCMasterPro.Api (.NET 10)   |
 |  (Windows + web)     | <----> |  runs on the shop PC          |
 |  customers, jobs,    |        |  localhost:5080               |
 |  scan, review, bills |        |                               |
 +----------------------+        |  Documents  : QR + OCR + parse |
                                 |  Customers  : one profile      |
 +----------------------+        |  Jobs       : application flow |
 |  Browser extension   |  HTTP  |  FieldMaps  : profile->portal  |
 |  (Chrome / Edge)     | <----> |  Robots     : Playwright flows |
 |  fills the portal    |        |  ReXL bridge: invoice/party/fee|
 |  page that is open   |        +---------------+---------------+
 +----------------------+                        |
                                                 | HTTPS (device token)
                                                 v
                                       +--------------------+
                                       |  ReXL server       |
                                       |  (other repo)      |
                                       +--------------------+
```

| Part | Where | What it does |
|---|---|---|
| `backend/` CSCMasterPro.Api | Shop PC, Windows service, PostgreSQL (or SQL Server) | All business logic. Same Clean Architecture as IDManager / ReXL: Domain -> Infrastructure -> Api, services return `OperationResult`. |
| `frontend/cscpro_app` | Flutter, Windows desktop + web | Operator screens: scan, review extracted fields, customer profile, job list, billing status. |
| `extension/` | Chrome/Edge (Manifest V3) | On a known portal page, shows a "Fill from CSCMasterPro" panel: pick the customer and job, then fills the fields using a field map. Works with whatever login/CAPTCHA/OTP the operator already did. |
| Robots (in Infrastructure) | Playwright for .NET, visible browser on the shop PC | For the most frequent, stable forms: walks the whole flow page by page and pauses for CAPTCHA, OTP and final submit. |

The robots run in the **Shop Agent on the shop PC** (the server sends them steps, docs/shop-agent.md); they need a visible
browser on the operator's screen, and ID images and Aadhaar data stay in the shop.

## 3. Reading documents (Documents module)

Order of attempts for each uploaded image/PDF:

1. **Aadhaar secure QR** - decode the QR on the Aadhaar letter/card/e-Aadhaar. It is a
   big decimal number -> bytes -> GZip -> fields split by byte 255, signed by UIDAI.
   It gives exact name, DOB, gender, address parts, last 4 digits of the Aadhaar
   number, and the photo. Check the signature against the UIDAI public certificate
   when it is available. Best source; no OCR errors.
2. **Local OCR** - Tesseract with `eng` + `tam` language data (Tamil cards and
   certificates). Image clean-up first: deskew, crop, grayscale, threshold.
3. **Card parsers** - rules per card type turn the OCR text into fields:
   PAN (`[A-Z]{5}[0-9]{4}[A-Z]`), Aadhaar (12 digits, Verhoeff check), voter ID
   (EPIC), ration card (smart card no., family members), mark sheets (register no.,
   marks), old community/income certificates.
4. **Operator review** - every field shows its source (QR / OCR) and confidence. Low
   confidence fields are highlighted. The operator corrects and saves. Nothing goes
   into the profile without this review.

Possible later: PaddleOCR (ONNX) if Tesseract is not good enough on Tamil text.

### Aadhaar rules

- Store only the **masked** Aadhaar number (XXXX XXXX 1234) in normal tables.
- If the full number is needed for a form, keep it in a separate encrypted column
  (data-protection key on the shop PC), show it only on the fill action, and log each
  use.
- Application uploads: the full picture in the Shop Agent's folder on a shop PC, a compressed
  copy on the server (docs/shop-agent.md).
- Original ID images are encrypted at rest and can be deleted per customer
  (retention setting, default 90 days after the last job).
- Application uploads also get a plain copy (shop's choice, 2026-12-05) in one folder per
  application, `{Storage:ApplicationsFolder}` (default `data/applications`), e.g.
  `2026-12-05_REV-101_3f2a9c1d/aadhaar-front.jpg`. It opens in File Explorer and lets an
  application be resumed after the encrypted copy expires. These copies are not encrypted
  and not deleted by retention: keep the folder on this PC, out of cloud-synced folders.

## 4. Customer profile (Customers module)

One profile per person, plus family links (father/mother/spouse/guardian), because
certificates ask for the parents' details and the ration card already lists the
family.

The profile holds **canonical fields** with stable keys, for example
`name.en`, `name.ta`, `dob`, `gender`, `father.name.en`, `address.door`,
`address.street`, `address.village`, `address.taluk`, `address.district`,
`address.pincode`, `mobile`, `email`, `pan`, `aadhaar.masked`, `epic`,
`ration.card_no`, `community`, `caste`, `annual_income`, `education[]`.

Each field keeps where it came from (QR, OCR of which document, operator typed) and
when. Portals are filled only from these keys.

## 5. Jobs (Jobs module)

A job is one application for one customer:

```
Draft -> DocumentsReady -> Filling -> WaitingForOperator (captcha/otp/submit)
      -> Submitted (application no. saved) -> Delivered (certificate/PAN received)
      -> Billed (ReXL invoice created)
```

Each job has a **service type** (e.g. `tn.esevai.community_certificate`,
`pan.new_49a`, `pan.correction`, `tn.college.ug_admission`, `exam.tnpsc`), the
customer, the fees (service charge + govt fee), the application/acknowledgement
number, uploaded files and a status history.

A service type lists the documents it needs, so the job screen can show
"missing: income proof".

## 6. Filling portals (FieldMaps + extension + robots)

A **field map** says, for one portal page, how to fill each field:

```json
{
  "serviceType": "tn.esevai.community_certificate",
  "page": "applicant-details",
  "match": { "urlContains": "/esevai/", "titleContains": "Applicant" },
  "fields": [
    { "selector": "#applicantName", "from": "name.en", "kind": "text" },
    { "selector": "#gender",        "from": "gender",  "kind": "select",
      "values": { "M": "Male", "F": "Female", "T": "Transgender" } },
    { "selector": "#dob",           "from": "dob",     "kind": "date", "format": "dd/MM/yyyy" }
  ]
}
```

- Field maps are data (JSON in the database), not code, so a portal change is fixed by
  editing the map, not by shipping a new build.
- The **extension** finds the map that matches the open page, asks the backend for the
  values, fills the fields, and highlights anything it could not fill.
- A **robot** is a list of pages; each page uses the same field map, then a step
  such as "click Next", "upload file", "wait for operator".
- Field selectors are captured from the real portals with a "record" mode in the
  extension (operator clicks a field, picks the profile key). See
  [portals-tn.md](portals-tn.md).

## 6a. Config page (admin only)

- **Portal logins**: portal, login page address, user ID, password. The password is
  encrypted on the shop PC (Data Protection, DPAPI-protected keys), never sent back to
  the screen, and read only by the portal robot; each read is audited with the
  application it was for. The robot types the user ID and password; the operator
  types CAPTCHA and OTP.
- **Payment accounts**: net banking (bank, holder, account number encrypted and shown
  masked, IFSC), UPI ID, portal wallet, or cash; one is the default for fees. Card
  numbers, CVV, bank login passwords and OTPs are not stored: the operator completes
  the bank's own step.

## 7. ReXL bridge

See [rexl-bridge.md](rexl-bridge.md). In short, after a job is submitted:

- the customer is created/updated as a ReXL party (matched by mobile),
- a sales invoice is posted: service charge + govt fee lines,
- the govt fee paid on the portal is posted as an expense/purchase,

through one `IRexlBridge` interface, with an outbox table so nothing is lost when the
ReXL server is not reachable.

## 8. Backend layout

```
backend/src/
  CSCMasterPro.Domain/          Entities, Dtos, Enums, OperationResult - no logic
  CSCMasterPro.Infrastructure/  DbContext + services, by feature:
      Documents/  (QrAadhaar, Ocr, Parsers)
      Customers/
      Jobs/
      FieldMaps/
      Robots/     (Playwright)
      Rexl/       (bridge + outbox)
      Security/
  CSCMasterPro.Api/             Program.cs + Endpoints/ (Minimal API, thin)
```

Same rules as the sibling projects: business logic only in Infrastructure services,
endpoints only map `OperationResult` to HTTP status codes.


## Print service (PRT)

One service, category "Printing", portal key `none` (no e-Sevai). An application of it opens the print panel
(`print_card_panel.dart`) instead of the e-Sevai steps. One upload for everything: the operator picks a scan or
picture; the app finds the pieces (`scan-page/find`), the operator crops, turns and straightens them in the same
split dialog and says what each piece is: "Card n - Front", "Card n - Back", "Photo" or "Document". The server cuts
them for this request only (`scan-page/cut`, `ScanPageService.CutForPrint`: nothing is stored) and the browser lays
them out on A4 or A3 sheets (`foundation/print_layout.dart`, 300 dpi) and prints them (`printSheets`).

- Cards: the front and back with the same card number are merged side by side at 85.6 x 54 mm, thin cut lines, one pair per row.
- Photos (35 x 45 mm only): on 4 x 6 inch ("6x4") photo sheets; one or more photos share a sheet (up to 8 copies together, e.g. 4 + 4), turned a quarter,
  2 across and up to 4 down from the top left (4 = the top two rows). Not on A4 / A3; printed as its own document.
- Documents: on a print page, Full / Half / Quarter page, one copy of each.
- Cards and documents are put on print pages (Page 1, 2 ...), each with its paper (A4 / A3). Print buttons: all A4
  sheets, all A3 sheets, all 6x4 sheets. More scans can be added (e.g. the backs on another page).

- Folder on the shop PC: a Print application has its own folder in the Shop Agent's images folder, named by the operator
  (`Job.FolderLabel`, set with `PUT /api/applications/{id}/folder-name`; one name, one application). The browser sends
  the prepared pieces and the printed sheets straight to the agent on this PC (`127.0.0.1:47821`, `POST /save`,
  `POST /delete`: only the server's own page, only inside the images folder); they never go through the server.
  The browser also keeps a copy (IndexedDB, `foundation/local_store.dart`) so the application reopens as it was left.
- Which PC: every application records the Shop PC (agent key) it was started on (`Job.AgentId` / `AgentName`, from the
  X-Agent-Id header); the Applications list shows its name.
- Save as a file: each Card (front and back merged, real size, no page), Photo and Document tile has a save button.
  It opens a preview of the picture made smaller as a JPEG to a chosen file size (50 KB ... 2 MB or typed; the quality is
  lowered first, never below 0.5, then the picture is made smaller, like a chat app), so the operator can zoom and
  check it is readable, then saves it in the application's folder on this PC (agent `/save`) or downloads it. Done in the
  browser (`web/index.html` cscImage, `foundation/image_compress.dart`, `widgets/file_save_dialog.dart`).
