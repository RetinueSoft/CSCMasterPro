# Portals - first set (Tamil Nadu)

Field selectors are **not** written from memory. Each portal page is captured from the
live site with the extension's record mode and stored as a field map. This list is the
order of work; tick each page as its map is recorded and tested.

## Certificates - TNeGA e-Sevai (operator login)

| Service type key | Service | Needs |
|---|---|---|
| `tn.esevai.community_certificate` | Community certificate | Aadhaar, ration card, parent's community certificate / school TC |
| `tn.esevai.income_certificate` | Income certificate | Aadhaar, ration card, income proof |
| `tn.esevai.nativity_certificate` | Nativity certificate | Aadhaar, ration card, school TC / birth proof |
| `tn.esevai.first_graduate` | First graduate certificate | Aadhaar, ration card, parents' education proof, TC |
| `tn.esevai.obc_certificate` | OBC certificate (central) | Aadhaar, community cert, income proof |

## PAN

| Service type key | Service |
|---|---|
| `pan.new_49a` | New PAN (Form 49A) - NSDL (Protean) or UTIITSL, as the shop's agency |
| `pan.correction` | PAN change / correction |

## College and exams

| Service type key | Service |
|---|---|
| `tn.college.ug_admission` | TN Government Arts & Science UG admission |
| `tn.college.engineering` | TNEA engineering counselling registration |
| `exam.tnpsc` | TNPSC one-time registration + exam apply |

Further portals are added the same way: new service type, recorded field maps, and
optionally a robot for the whole flow.

## Rules for every portal

- The operator logs in, types CAPTCHAs and OTPs, and presses the final Submit / Pay.
- After submit, the operator (or the extension, if the page shows it) saves the
  application/acknowledgement number into the job.
