#!/usr/bin/env bash
set -euo pipefail

transfer=$1
expected_hash=$2
root=/opt/skybattle-server
service=skybattle-server.service
executable=SkyBattle3DServer.x86_64
runtime=data_SkyBattle3D_linuxbsd_x86_64

[[ $(uname -m) == x86_64 && $expected_hash =~ ^[[:xdigit:]]{64}$ ]]
install -d -m 0755 "$root/releases"
exec 9>"$root/deploy.lock"
flock -n 9

printf '%s  %s\n' "$expected_hash" "$transfer/server.tar.gz" | sha256sum --check --status
if ! id -u skybattle >/dev/null 2>&1; then
    useradd --system --user-group --home-dir /var/lib/skybattle-server --shell /usr/sbin/nologin skybattle
fi

release="$root/releases/$expected_hash"
staging=$(mktemp -d "$root/releases/.incoming.XXXXXX")
trap 'rm -rf -- "$staging"' EXIT
if [[ ! -d $release ]]; then
    tar --extract --gzip --no-same-owner --no-same-permissions \
        --file "$transfer/server.tar.gz" --directory "$staging"
    test -f "$staging/$executable"
    test -s "$staging/SkyBattle3DServer.pck"
    test -s "$staging/$runtime/SkyBattle3D.dll"
    chmod 0755 "$staging" "$staging/$executable"
    dependencies=$(ldd "$staging/$executable" "$staging/$runtime/libcoreclr.so")
    if [[ $dependencies == *'not found'* ]]; then
        printf '%s\n' "$dependencies" >&2
        exit 1
    fi
    mv -- "$staging" "$release"
fi

install -m 0644 "$transfer/$service" "/etc/systemd/system/$service"
systemctl daemon-reload

previous=$(readlink "$root/current" || true)
activate_release() {
    ln -sfn -- "$1" "$root/.next-release"
    mv -Tf -- "$root/.next-release" "$root/current"
}

wait_for_listener() {
    local pid listeners
    for ((attempt = 0; attempt < 25; attempt++)); do
        pid=$(systemctl show --property=MainPID --value "$service")
        listeners=$(ss -Hlunp 'sport = :7777')
        if [[ $pid != 0 && $listeners == *"pid=$pid,"* ]]; then
            return 0
        fi
        sleep 1
    done
    return 1
}

activate_release "$release"
if systemctl restart "$service" && wait_for_listener; then
    systemctl enable "$service"
    printf 'Release %s active on UDP 7777\n' "$expected_hash"
else
    journalctl --unit "$service" --lines 35 --no-pager >&2
    if [[ -n $previous && $previous != "$release" ]]; then
        activate_release "$previous"
        systemctl restart "$service" && wait_for_listener
        printf 'Restored %s\n' "$previous" >&2
    else
        systemctl stop "$service"
    fi
    exit 1
fi
