#!/usr/bin/env bash
# Installs or updates CSCMasterPro on the server, from the release branch. Needs /root/common
# (RetinueSoft/VpsSetup); /root/common/setup.sh installs it the first time. See docs/deploy-vps.md.
#
#   sudo /root/cscmasterpro/update.sh                 newest release build
#   sudo /root/cscmasterpro/update.sh --backup        back up the database first, then update
#   sudo /root/cscmasterpro/update.sh sha-1a2b3c4     run a specific build (rollback); tags: GitHub → Packages → cscmasterpro-api
#
# Each run: updates this script, downloads docker-compose.yml and .env.example from release, adds new settings
# to /root/common/env/cscmasterpro.env (your values are kept), pulls the images and restarts what changed.
# The API applies database migrations and seeds the reference data itself when it starts. On a database
# with no login yet, it asks for the admin's password (create-admin); the password is never stored in a file.
set -euo pipefail

NAME="cscmasterpro"
REPO="RetinueSoft/CSCMasterPro"

[ -f /root/common/lib.sh ] || { echo "/root/common is missing: run VpsSetup's setup.sh first"; exit 1; }
. /root/common/lib.sh

need_root "$@"
cd "$(dirname "$(readlink -f "$0")")"
[ -d .git ] || [ -d ../.git ] && die "this is the source repository; run it on the server as /root/$NAME/update.sh"
with_lock "$NAME"
load_token
self_update "$REPO" deploy/update.sh "$@"

BACKUP=0; TAG=latest
for arg in "$@"; do
    case "$arg" in
        --backup) BACKUP=1 ;;
        -*)       die "unknown option $arg" ;;
        *)        TAG="$arg" ;;
    esac
done

# 1. Deployment files from the release branch.
fetch_files "$REPO" "$RELEASE_BRANCH" docker-compose.yml:docker-compose.yml .env.example:.env.example

# 2. Settings: /root/common/.env (shared, e.g. POSTGRES_PASSWORD) + /root/common/env/cscmasterpro.env (this app).
ENV_FILE="$(app_env_path "$NAME")"
link_app_env "$NAME"
sync_env .env.example "$ENV_FILE" || true
if [ -z "$(env_get "$ENV_FILE" JWT_KEY)" ]; then
    env_set "$ENV_FILE" JWT_KEY "$(od -An -N32 -tx1 /dev/urandom | tr -d ' \n')"
    log "generated a random JWT_KEY"
fi
env_set "$ENV_FILE" APP_IMAGE_TAG "$TAG"
load_app_env "$NAME"
[ -n "${POSTGRES_PASSWORD:-}" ] || die "POSTGRES_PASSWORD is empty: set it in $COMMON_DIR/.env (shared by all apps)"
[ -n "${JWT_KEY:-}" ] || die "JWT_KEY is empty in $ENV_FILE"

# 3. Images.
log "pulling images ($TAG)"
ghcr_login
app_compose "$NAME" pull api ui

# 4. Database, optional backup, then everything. --wait: the API is healthy once its migrations and seeding are done.
app_compose "$NAME" up -d --wait postgres
if [ "$BACKUP" = 1 ]; then
    /root/common/backup-db.sh "$NAME" || die "backup failed; nothing was updated"
fi
app_compose "$NAME" up -d --wait --remove-orphans
docker image prune -f >/dev/null

# 5. The admin login, once, on a fresh database. The password is typed here and only its hash is stored.
if ! app_compose "$NAME" exec -T api dotnet CSCMasterPro.Api.dll admin-status >/dev/null; then
    if [ -t 0 ]; then
        log "no login yet: create the admin ${SEED_ADMIN_PHONE:-9943135008}"
        app_compose "$NAME" exec api dotnet CSCMasterPro.Api.dll create-admin \
            || log "admin not created; run again: app-compose $NAME exec api dotnet CSCMasterPro.Api.dll create-admin"
        log "next: copy the service setup from the shop PC (import-services, docs/deploy-vps.md step 4)"
    else
        log "no login yet. Create the admin: app-compose $NAME exec api dotnet CSCMasterPro.Api.dll create-admin"
    fi
fi

docker inspect -f '{{index .Config.Labels "org.opencontainers.image.revision"}}' cscmasterpro-api > .deployed_sha 2>/dev/null || true
app_compose "$NAME" ps
log "$NAME is running $(docker inspect -f '{{.Config.Image}}' cscmasterpro-api) + ui ($(cut -c1-7 .deployed_sha))"
