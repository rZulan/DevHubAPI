#!/usr/bin/env bash
set -euo pipefail
umask 0077
release=${1:?Release ID required}
[[ "$release" =~ ^[0-9]{14}-[a-f0-9]{8}$ ]] || exit 2
exec 9>/run/lock/zphiro-publish.lock
flock -n 9 || { echo 'Another deployment is running.'; exit 1; }
stage="/opt/zphiro/releases/$release"
api_link=/opt/zphiro/current
client_link=/var/www/zphiro/current
client_next="/var/www/zphiro/releases/$release"
settings=/etc/zphiro/appsettings.Production.json
test -d "$stage"
test -r "$settings"
test -L "$api_link"
test -L "$client_link"
api_previous=$(readlink -f "$api_link")
client_previous=$(readlink -f "$client_link")
test -d "$api_previous/api"
test -s "$client_previous/index.html"
api_changed=0
client_changed=0
stopped=0
database_stopped=0
trap 'if (( database_stopped )); then systemctl start mssql-server; fi; if (( stopped )); then systemctl start zphiro; fi' EXIT
trap 'exit 143' TERM
trap 'exit 130' INT
switch_release() {
    local link=$1 destination=$2
    ln -s "$destination" "$link.$release"
    mv -Tf "$link.$release" "$link"
}
rollback() {
    status=$?
    trap - ERR
    set +e
    if (( client_changed )); then
        switch_release "$client_link" "$client_previous"
    fi
    if (( api_changed )); then
        systemctl stop zphiro
        stopped=1
        switch_release "$api_link" "$api_previous"
    fi
    echo 'Deployment failed. Previous release links restored. Applied database migrations may need separate review.'
    exit "$status"
}
trap rollback ERR
if [[ -f "$stage/api.tar.gz" ]]; then
    mkdir "$stage/api"
    tar -xzf "$stage/api.tar.gz" -C "$stage/api"
    test -f "$stage/api/DevHub.Api"
    ln -s "$settings" "$stage/api/appsettings.Production.json"
    chown -R root:zphiro "$stage/api"
    find "$stage/api" -type d -exec chmod 750 {} +
    find "$stage/api" -type f -exec chmod 640 {} +
    chmod 750 "$stage/api/DevHub.Api"
    runuser -u zphiro -- test -x "$stage/api/DevHub.Api"
    runuser -u zphiro -- test -r "$stage/api/appsettings.Production.json"
fi
if [[ -f "$stage/client.tar.gz" ]]; then
    mkdir "$client_next"
    tar -xzf "$stage/client.tar.gz" -C "$client_next"
    test -s "$client_next/index.html"
    test -s "$client_next/installers/zphiro-workshop-windows-x64.exe"
    chmod -R a+rX "$client_next"
fi
if [[ -d "$stage/api" ]]; then
    if [[ -f "$stage/efbundle" ]]; then
        test -s "$stage/database-backup.tar.gz"
        mkdir "$stage/database-backup"
        tar -xzf "$stage/database-backup.tar.gz" -C "$stage/database-backup"
        chmod 700 "$stage/database-backup/DatabaseBackup"
        "$stage/database-backup/DatabaseBackup" check-source
    fi
    systemctl stop zphiro
    stopped=1
    if [[ -f "$stage/efbundle" ]]; then
        backup_directory="/var/backups/zphiro/$release"
        install -d -m 0700 "$backup_directory"
        backup_archive="$backup_directory/before-migration.tar.gz"
        test ! -e "$backup_archive"
        test ! -e "$backup_archive.aesgcm"
        systemctl stop mssql-server
        database_stopped=1
        tar -czf "$backup_archive" -C /var/opt/mssql/data Zphiro.mdf Zphiro_log.ldf
        systemctl start mssql-server
        database_stopped=0
        gzip -t "$backup_archive"
        "$stage/database-backup/DatabaseBackup" "$release"
        chmod 700 "$stage/efbundle"
        (cd "$stage/api"; ASPNETCORE_ENVIRONMENT=Production DOTNET_ENVIRONMENT=Production "$stage/efbundle")
    fi
    switch_release "$api_link" "$stage"
    api_changed=1
    systemctl start zphiro
    stopped=0
    healthy=0
    for attempt in {1..30}; do
        code=$(curl -s -o /dev/null -w '%{http_code}' -H 'X-Forwarded-Proto: https' http://127.0.0.1:5000/api/users/me || true)
        if [[ "$code" == 401 ]]; then healthy=1; break; fi
        sleep 1
    done
    test "$healthy" = 1
fi
if [[ -d "$client_next" ]]; then
    switch_release "$client_link" "$client_next"
    client_changed=1
    curl --fail --location --silent --output /dev/null https://zphiro.com/downloads
    curl --fail --silent --head --output /dev/null https://zphiro.com/installers/zphiro-workshop-windows-x64.exe
fi
curl --fail --silent --output /dev/null https://zphiro.com/login
echo "Release $release deployed. Previous files retained in $stage."
