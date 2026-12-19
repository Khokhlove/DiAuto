#!/usr/bin/env bash
# Резервная копия PostgreSQL (custom dump, восстанавливается pg_restore).
# Запускается от пользователя diavto; пароль берётся из /opt/diavto/.pgpass или PGPASSWORD.
set -euo pipefail

DB_NAME="${DB_NAME:-diavto}"
DB_USER="${DB_USER:-diavto}"
DB_HOST="${DB_HOST:-127.0.0.1}"
DB_PORT="${DB_PORT:-5432}"
BACKUP_DIR="${BACKUP_DIR:-/opt/diavto/backups}"
KEEP_DAYS="${KEEP_DAYS:-14}"
STAMP="$(date +%F_%H-%M-%S)"
TARGET="${BACKUP_DIR}/diavto-${STAMP}.dump"

if [ -f /opt/diavto/.pgpass ]; then
  export PGPASSFILE=/opt/diavto/.pgpass
fi

mkdir -p "${BACKUP_DIR}"
cd "${BACKUP_DIR}"
pg_dump -h "${DB_HOST}" -p "${DB_PORT}" -U "${DB_USER}" -d "${DB_NAME}" \
  --format=custom --compress=6 --no-owner --no-privileges --file="${TARGET}"

find "${BACKUP_DIR}" -name 'diavto-*.dump' -type f -mtime "+${KEEP_DAYS}" -delete

echo "DiAvto backup: ${TARGET}"
