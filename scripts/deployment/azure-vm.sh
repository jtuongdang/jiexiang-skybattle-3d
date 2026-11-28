#!/usr/bin/env bash
set -euo pipefail

script_dir=$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)
project_dir=$(cd -- "$script_dir/../.." && pwd)
# This file is local to the operator's checkout and must be kept private.
ops_env="$project_dir/.skybattle-ops.env"
if [[ -f $ops_env ]]; then
    source "$ops_env"
fi
group=${SKYBATTLE_RESOURCE_GROUP:-}
vm=${SKYBATTLE_VM:-}
host=${SKYBATTLE_HOST:-}
user=${SKYBATTLE_SSH_USER:-azureuser}
key=${SKYBATTLE_SSH_KEY:-}
remote="$user@$host"
ssh_options=(-o BatchMode=yes -o StrictHostKeyChecking=yes -o IdentitiesOnly=yes -o ConnectTimeout=8 -i "$key")

vm_command() {
    local operation=$1
    shift
    : "${group:?Set SKYBATTLE_RESOURCE_GROUP in .skybattle-ops.env}"
    : "${vm:?Set SKYBATTLE_VM in .skybattle-ops.env}"
    if [[ -n ${SKYBATTLE_SUBSCRIPTION:-} ]]; then
        az vm "$operation" --subscription "$SKYBATTLE_SUBSCRIPTION" --resource-group "$group" --name "$vm" "$@"
    else
        az vm "$operation" --resource-group "$group" --name "$vm" "$@"
    fi
}

require_ssh() {
    : "${host:?Set SKYBATTLE_HOST in .skybattle-ops.env}"
    : "${key:?Set SKYBATTLE_SSH_KEY in .skybattle-ops.env}"
    test -r "$key"
}

power_state() {
    vm_command get-instance-view --query "instanceView.statuses[?starts_with(code, 'PowerState/')].code | [0]" --output tsv
}

health() {
    require_ssh
    ssh "${ssh_options[@]}" "$remote" 'set -e
        systemctl is-active --quiet skybattle-server
        cat /proc/uptime
        curl -fsS --max-time 4 -H Metadata:true --noproxy "*" "http://169.254.169.254/metadata/instance/compute?api-version=2021-02-01" |
            python3 -c "import json,sys; vm=json.load(sys.stdin); print(vm[\"vmSize\"],vm[\"location\"])"
        cat /var/lib/skybattle-server/status.json' | python3 "$script_dir/admin-status.py"
}

enable_idle_stop() {
    require_ssh
    local vm_id role_scope subscription role_name role_id role_actions principal assignment
    vm_id=$(vm_command show --query id -o tsv)
    [[ $vm_id =~ ^/subscriptions/[[:xdigit:]-]{36}/resourceGroups/[a-zA-Z0-9_.()-]+/providers/Microsoft\.Compute/virtualMachines/[a-zA-Z0-9_.-]+$ ]]
    role_scope=${vm_id%/providers/*}
    subscription=$(cut -d / -f 3 <<< "$vm_id")
    role_name="SkyBattle VM Deallocate ($group/$vm)"
    role_id=$(az role definition list --subscription "$subscription" --scope "$role_scope" --name "$role_name" --query '[0].name' -o tsv)
    if [[ -z $role_id ]]; then
        local definition
        definition=$(python3 - "$role_name" "$role_scope" <<'PY'
import json, sys
print(json.dumps({
    "Name": sys.argv[1], "Description": "Allows SkyBattle to deallocate its idle VM.",
    "IsCustom": True, "Actions": ["Microsoft.Compute/virtualMachines/deallocate/action"],
    "NotActions": [], "DataActions": [], "NotDataActions": [], "AssignableScopes": [sys.argv[2]],
}))
PY
)
        role_id=$(az role definition create --subscription "$subscription" --role-definition "$definition" --query name -o tsv)
    fi
    role_actions=$(az role definition list --subscription "$subscription" --name "$role_id" --query '[0].permissions[].actions[]' -o tsv)
    [[ $role_actions == Microsoft.Compute/virtualMachines/deallocate/action ]]

    principal=$(vm_command show --query identity.principalId -o tsv)
    if [[ -z $principal ]]; then
        principal=$(vm_command identity assign --identities '[system]' --query principalId -o tsv)
    fi
    [[ $principal =~ ^[[:xdigit:]-]{36}$ && $role_id =~ ^[[:xdigit:]-]{36}$ ]]
    assignment=$(az role assignment list --subscription "$subscription" --assignee-object-id "$principal" \
        --scope "$vm_id" --role "$role_id" --fill-principal-name false --query "[?scope=='$vm_id'].id | [0]" -o tsv)
    if [[ -z $assignment ]]; then
        az role assignment create --subscription "$subscription" --assignee-object-id "$principal" \
            --assignee-principal-type ServicePrincipal --scope "$vm_id" --role "$role_id" --output none
    fi
    printf 'SKYBATTLE_AZURE_VM_RESOURCE_ID=%s\n' "$vm_id" | ssh "${ssh_options[@]}" "$remote" \
        'set -e; sudo -n install -d -m 0750 /etc/skybattle-server; sudo -n tee /etc/skybattle-server/azure.env >/dev/null; sudo -n chmod 0640 /etc/skybattle-server/azure.env; sudo -n systemctl restart skybattle-server'
    printf 'Idle auto-stop configured for the VM. Azure RBAC may take time to propagate.\n'
}

deploy() (
    require_ssh
    local artifact=${1:-"$project_dir/builds/azure-v1/linux-x64-dedicated-server"}
    local archive_dir remote_dir='' archive hash
    test -f "$artifact/SkyBattle3DServer.x86_64"
    test -s "$artifact/SkyBattle3DServer.pck"
    test -s "$artifact/data_SkyBattle3D_linuxbsd_x86_64/SkyBattle3D.dll"
    archive_dir=$(mktemp -d)
    cleanup() {
        rm -rf -- "$archive_dir"
        if [[ -n $remote_dir ]]; then
            ssh "${ssh_options[@]}" "$remote" "rm -rf -- '$remote_dir'" || true
        fi
    }
    trap cleanup EXIT
    archive="$archive_dir/server.tar.gz"
    COPYFILE_DISABLE=1 tar --no-xattrs -czf "$archive" -C "$artifact" \
        SkyBattle3DServer.x86_64 SkyBattle3DServer.pck data_SkyBattle3D_linuxbsd_x86_64
    hash=$(shasum -a 256 "$archive" | awk '{print $1}')
    remote_dir=$(ssh "${ssh_options[@]}" "$remote" 'mktemp -d /tmp/skybattle-deploy.XXXXXX')
    if [[ ! $remote_dir =~ ^/tmp/skybattle-deploy\.[[:alnum:]]{6}$ ]]; then
        remote_dir=''
        printf 'Unexpected remote staging directory\n' >&2
        exit 1
    fi
    scp "${ssh_options[@]}" "$archive" "$script_dir/install-server.sh" \
        "$script_dir/skybattle-server.service" "$remote:$remote_dir/"
    ssh "${ssh_options[@]}" "$remote" "sudo -n bash '$remote_dir/install-server.sh' '$remote_dir' '$hash'"
)

case ${1:-} in
    start)
        vm_command start --output none
        power_state
        ;;
    stop)
        vm_command deallocate --output none
        state=$(power_state)
        printf '%s\n' "$state"
        [[ $state == PowerState/deallocated ]]
        ;;
    restart)
        vm_command restart --output none
        power_state
        ;;
    status)
        state=$(power_state)
        printf '%s\n' "$state"
        if [[ $state == PowerState/running ]]; then
            health
        fi
        ;;
    health)
        health
        ;;
    admin-tunnel)
        require_ssh
        printf 'Azure Admin: http://127.0.0.1:5181/admin (keep this terminal open)\n'
        exec ssh "${ssh_options[@]}" -NT -o ExitOnForwardFailure=yes \
            -o ServerAliveInterval=30 -o ServerAliveCountMax=3 \
            -L 127.0.0.1:5181:127.0.0.1:5180 "$remote"
        ;;
    room)
        shift
        require_ssh
        printf -v room_command '%q ' sudo -n /usr/local/bin/skybattle room "$@"
        exec ssh "${ssh_options[@]}" -T -- "$remote" "$room_command"
        ;;
    enable-idle-stop)
        enable_idle_stop
        ;;
    deploy)
        deploy "${2:-}"
        ;;
    *)
        printf 'Usage: %s {start|stop|restart|status|health|admin-tunnel|enable-idle-stop|deploy [linux-build-directory]}\n' "$0" >&2
        printf '       %s room {create [--max-players N]|status CODE|start CODE|close CODE}\n' "$0" >&2
        exit 2
        ;;
esac
