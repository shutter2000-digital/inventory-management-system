#!/bin/sh
# Run from the backup scheduler with a protected libpq service and encrypted destination.
set -eu
umask 077
: "${PGDATABASE:?Set PGDATABASE explicitly}"
: "${PGUSER:?Set PGUSER explicitly}"
destination=${1:?Supply an existing private backup directory}
case "$destination" in
    /*) ;;
    *) echo "Use an absolute destination path" >&2; exit 2 ;;
esac
test -d "$destination"
stamp=$(date -u +%Y%m%dT%H%M%SZ)
directory=$(mktemp -d "$destination/ims-$stamp-XXXXXXXX")
archive="$directory/inventory.dump"
# Only directories with a completed checksum manifest are eligible for restore.
pg_dump --no-password --format=custom --file="$archive"
pg_restore --list "$archive" >/dev/null
(
    cd "$directory"
    sha256sum inventory.dump > SHA256SUMS.partial
    mv SHA256SUMS.partial SHA256SUMS
)
printf '%s\n' "$directory"
