#!/bin/sh
# Without arguments: saves the database once a day and keeps the last 14.
# "restore <file>": puts one back. Stop the web app first; this replaces everything in the database.
set -eu
umask 077
trap 'exit 0' TERM INT
cd /backup
if [ "${1:-}" = restore ]; then
    pg_restore --clean --if-exists --no-owner --single-transaction --exit-on-error -d "$PGDATABASE" "database/$(basename "$2")"
    echo "Restored $2"
    exit 0
fi

mkdir -p database videos
# The web app copies the videos here, and runs as this user.
chmod a+x . 2>/dev/null || true
chown 1654 videos 2>/dev/null || true
chmod 755 database
while true; do
    file="database/$(date -u +%Y-%m-%d).dump"
    if [ ! -f "$file" ]; then
        if pg_dump -Fc -f "$file.part" && pg_restore --list "$file.part" >/dev/null; then
            mv "$file.part" "$file"
            echo "Saved $file"
            ls -1 database/*.dump | head -n -14 | while read -r old; do rm -- "$old"; done
        else
            echo "The database could not be saved; trying again in ten minutes" >&2
        fi
    fi
    sleep 600 & wait $!
done
