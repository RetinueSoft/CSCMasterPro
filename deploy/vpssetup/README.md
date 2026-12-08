# Changes for RetinueSoft/VpsSetup

CSCMasterPro is added to the server through the VpsSetup repository (a `feature/...` branch + pull
request there, then `release`). These are the three changes; see `docs/deploy-vps.md`.

1. `apps.conf`, one line:

   ```
   cscmasterpro      RetinueSoft/CSCMasterPro       app     postgres  cscmasterpro-postgres   CSCMasterPro                  postgres  -
   ```

2. `caddy/sites/cscmasterpro.caddy`: copy `cscmasterpro.caddy` from this folder.

3. `PORTS.md`: add

   | App | Public | Also | App port (127.0.0.1) | Setting |
   |---|---|---|---|---|
   | CSCMasterPro UI | 8088 | | 18088 | `UI_HOST_PORT` |
   | CSCMasterPro API | 8188 | | 18188 | `API_HOST_PORT` |

   and the database `5437 | CSCMasterPro (CSCMasterPro) | POSTGRES_HOST_PORT`. The VPS provider's firewall
   must allow 8088 and 8188 (TCP). Caddy runs with `network_mode: host`, so nothing else changes.
