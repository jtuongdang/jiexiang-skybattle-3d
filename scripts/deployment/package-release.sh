#!/usr/bin/env bash
set -euo pipefail

script_dir=$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)
project_dir=$(cd -- "$script_dir/../.." && pwd)

fail() {
    printf '%s\n' "$*" >&2
    exit 1
}

run_godot() {
    "$godot" --headless --path "$source_dir" "$@" 2>&1 | tee "$work/godot.log"
    if grep -Eq '^(ERROR|SCRIPT ERROR):' "$work/godot.log"; then
        fail 'Godot reported an import or export error.'
    fi
}

version=${1:-}
if [[ $# != 1 || ! $version =~ ^[0-9]+\.[0-9]+\.[0-9]+(-[a-zA-Z0-9][a-zA-Z0-9.-]*)?$ ]]; then
    fail "Usage: $0 VERSION   (example: 1.1.0-rc.1)"
fi
signing_key=${SKYBATTLE_RELEASE_SIGNING_KEY:-"$HOME/.config/skybattle-release-signing/private.pem"}
[[ -s $signing_key ]] || fail 'Missing release signing key. See docs/AUTO_UPDATE.md before publishing.'
godot=${GODOT_BIN:-godot}
command -v "$godot" >/dev/null || fail 'Set GODOT_BIN to the Godot 4.7.2 .NET executable.'
[[ $(uname -s) == Darwin ]] || fail 'Run on macOS to package the .app bundle.'
[[ $("$godot" --version) == 4.7.2.stable.mono* ]] || fail 'Godot 4.7.2 .NET and matching export templates are required.'
for tool in dotnet npm rsync ditto zip tar shasum grep python3 makensis; do
    command -v "$tool" >/dev/null || fail "Missing tool: $tool (on macOS install NSIS with: brew install makensis)"
done

public_api_url=${SKYBATTLE_PUBLIC_API_URL:-}
public_game_host=${SKYBATTLE_PUBLIC_GAME_HOST:-}
dns_name='[A-Za-z0-9]([A-Za-z0-9-]*[A-Za-z0-9])?(\.[A-Za-z0-9]([A-Za-z0-9-]*[A-Za-z0-9])?)*\.[A-Za-z][A-Za-z0-9-]+'
client_folder=test-clients
if [[ -n $public_api_url || -n $public_game_host ]]; then
    [[ $public_api_url =~ ^https://$dns_name/?$ && $public_game_host =~ ^$dns_name$ ]] ||
        fail 'Set SKYBATTLE_PUBLIC_API_URL to an HTTPS origin and SKYBATTLE_PUBLIC_GAME_HOST to the public UDP hostname.'
    client_folder=player
else
    public_api_url=http://127.0.0.1:5180
    public_game_host=127.0.0.1
fi

release_root="$project_dir/builds/releases"
release="$release_root/$version"
[[ ! -e $release ]] || fail "Version already exists: $release"
mkdir -p -- "$release_root"
work=$(mktemp -d "$release_root/.stage.XXXXXXXX")
trap 'rm -rf -- "$work"' EXIT
source_dir="$work/project"
output="$work/output"
game="$output/internal/linux-x64-dedicated-server"
survival="$output/internal/linux-x64-survival-server"
api="$output/internal/api-linux-x64"
windows="$work/windows/SkyBattle3D"
mac="$work/mac/SkyBattle 3D.app"
mkdir -p -- "$source_dir" "$game" "$survival" "$api" "$windows" "$work/mac" "$output/$client_folder"

# Copy only the inputs Godot and the API build need. Local configuration stays out of staging.
exclude=(
    --exclude='node_modules/' --exclude='bin/' --exclude='obj/' --exclude='.DS_Store'
    --exclude='*.env' --exclude='*.env.*' --exclude='*.pem' --exclude='*.key'
    --exclude='*.pfx' --exclude='*.p12' --exclude='*.db*' --exclude='*.sqlite*'
    --exclude='client_secret*.json' --exclude='credentials.json' --exclude='secrets.json'
    --exclude='appsettings.Local.json' --exclude='appsettings.*.local.json'
    --exclude='game-db.local.txt' --exclude='override.cfg' --exclude='*.tsbuildinfo'
)
rsync -rlt --safe-links "${exclude[@]}" --exclude='*.zip' --exclude='*.tar*' \
    --exclude='/scripts/deployment/' --exclude='/scripts/asset_tools/' \
    "$project_dir/assets" "$project_dir/resources" "$project_dir/scenes" \
    "$project_dir/scripts" "$project_dir/shaders" "$project_dir/SkyBattle3D.csproj" "$source_dir/"
cp -- "$project_dir/project.godot" "$source_dir/project.godot"
printf '\n[skybattle]\nnetwork/api_url="%s"\nnetwork/game_host="%s"\nrelease/version="%s"\n' \
    "${public_api_url%/}" "$public_game_host" "$version" >> "$source_dir/project.godot"
base_version=${version%%-*}
sed -E \
    -e "s/^(application\/(short_version|version))=.*/\\1=\"$base_version\"/" \
    -e "s/^(application\/(file_version|product_version))=.*/\\1=\"$base_version.0\"/" \
    "$project_dir/export_presets.cfg" > "$source_dir/export_presets.cfg"

mkdir -p -- "$work/web/frontend" "$work/web/backend/SkyBattle3D.Api"
mkdir -p -- "$work/web/assets/fonts"
cp -- "$project_dir/assets/fonts/Inter.ttf" "$work/web/assets/fonts/"
mkdir -p -- "$work/web/assets/rockets" "$work/web/scripts/combat" "$work/web/scripts/network"
cp -- "$project_dir"/assets/rockets/*.glb "$project_dir/assets/rockets/catalog.json" "$work/web/assets/rockets/"
cp -- "$project_dir/scripts/combat/RocketCatalog.cs" "$project_dir/scripts/combat/HeavyAircraftTuning.cs" "$work/web/scripts/combat/"
cp -- "$project_dir/scripts/network/SurvivalTuning.cs" "$work/web/scripts/network/"
cp -- "$project_dir/scripts/network/SurvivalNpcTuning.cs" "$work/web/scripts/network/"
cp -- "$project_dir/scripts/network/WarshipBalance.cs" "$work/web/scripts/network/"
cp -- "$project_dir/scripts/network/SurvivalBotPlan.cs" "$work/web/scripts/network/"
cp -- "$project_dir/scripts/network/SurvivalEnergyPlan.cs" "$work/web/scripts/network/"
cp -- "$project_dir/scripts/network/SurvivalMapState.cs" "$work/web/scripts/network/"
cp -- "$project_dir/scripts/network/GameNotices.cs" "$project_dir/scripts/network/ReleaseVersion.cs" "$work/web/scripts/network/"
mkdir -p -- "$work/web/scripts/updates" "$work/web/resources"
cp -- "$project_dir/scripts/updates/UpdateCore.cs" "$work/web/scripts/updates/"
cp -- "$project_dir/resources/update-trust.json" "$work/web/resources/"
mkdir -p -- "$source_dir/backend/SkyBattle3D.Updater"
cp -- "$project_dir/backend/SkyBattle3D.Updater/Program.cs" "$project_dir/backend/SkyBattle3D.Updater/SkyBattle3D.Updater.csproj" "$source_dir/backend/SkyBattle3D.Updater/"
rsync -rlt --safe-links "${exclude[@]}" "$project_dir/frontend/admin" "$work/web/frontend/"
# Keep shipped SQLite migration scripts even though local SQLite database files are excluded.
rsync -rlt --safe-links --include='/Migrations/*.sqlite.sql' "${exclude[@]}" --exclude='/wwwroot/admin/' \
    "$project_dir/backend/SkyBattle3D.Api/" "$work/web/backend/SkyBattle3D.Api/"

if grep -rlE -- \
    '-----BEGIN [A-Z ]*PRIVATE KEY-----|GOCSPX-[a-zA-Z0-9_-]{15,}|AIza[a-zA-Z0-9_-]{35}|gh[pours]_[a-zA-Z0-9]{30,}|github_pat_[a-zA-Z0-9_]{30,}' \
    "$source_dir" "$work/web"; then
    fail 'Possible credential in build inputs. Review the file paths above.'
fi

(
    cd -- "$source_dir"
    dotnet new sln --format sln --name SkyBattle3D
    dotnet sln SkyBattle3D.sln add SkyBattle3D.csproj
)
run_godot --editor --import
run_godot --export-release 'macOS Client' "$mac"
run_godot --export-release 'Windows x64 Client' "$windows/SkyBattle3D.exe"
run_godot --export-release 'Linux x64 Dedicated Server' "$game/SkyBattle3DServer.x86_64"
run_godot --export-release 'Linux x64 Open World Survival Server' "$survival/SkyBattle3DServer.x86_64"

test -s "$mac/Contents/Resources/SkyBattle 3D.pck"
test -s "$mac/Contents/Resources/data_SkyBattle3D_macos_arm64/SkyBattle3D.dll"
test -s "$mac/Contents/Resources/data_SkyBattle3D_macos_x86_64/SkyBattle3D.dll"
test -s "$windows/SkyBattle3D.exe"
test -s "$windows/SkyBattle3D.pck"
test -s "$windows/data_SkyBattle3D_windows_x86_64/SkyBattle3D.dll"
# Godot on macOS skips embedding .ico into Windows .exe without Wine+rcedit; patch PE resources natively.
python3 "$script_dir/embed-windows-icon.py" "$windows/SkyBattle3D.exe" "$project_dir/assets/icons/app_icon.ico"
if [[ -f "$windows/SkyBattle3D.console.exe" ]]; then
    python3 "$script_dir/embed-windows-icon.py" "$windows/SkyBattle3D.console.exe" "$project_dir/assets/icons/app_icon.ico"
fi
test -x "$game/SkyBattle3DServer.x86_64"
test -s "$game/SkyBattle3DServer.pck"
test -s "$game/data_SkyBattle3D_linuxbsd_x86_64/SkyBattle3D.dll"
test -x "$survival/SkyBattle3DServer.x86_64"
test -s "$survival/SkyBattle3DServer.pck"
test -s "$survival/data_SkyBattle3D_linuxbsd_x86_64/SkyBattle3D.dll"

# Helpers are self-contained: players do not need to install .NET separately.
for rid in win-x64 osx-arm64 osx-x64; do
    dotnet publish "$source_dir/backend/SkyBattle3D.Updater" -c Release -r "$rid" --self-contained \
        -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugSymbols=false -p:DebugType=none \
        -warnaserror:NU1903,NU1904 -o "$work/updater/$rid"
done
mkdir -p -- "$windows/updater" "$mac/Contents/Resources/updater/osx-arm64" "$mac/Contents/Resources/updater/osx-x64"
cp -- "$work/updater/win-x64/SkyBattle3D.Updater.exe" "$windows/updater/"
cp -- "$work/updater/osx-arm64/SkyBattle3D.Updater" "$mac/Contents/Resources/updater/osx-arm64/"
cp -- "$work/updater/osx-x64/SkyBattle3D.Updater" "$mac/Contents/Resources/updater/osx-x64/"
python3 - "$mac/Contents/Resources/skybattle-install.json" "$windows/skybattle-install.json" "$version" <<'PYMARKER'
import json, pathlib, sys
for path, platform in ((sys.argv[1], 'macOS'), (sys.argv[2], 'windows-x64')):
    pathlib.Path(path).write_text(json.dumps({'product':'SkyBattle3D','version':sys.argv[3],'platform':platform}))
PYMARKER
# Adding helpers changes the bundle seal. Re-sign the completed bundle using the configured identity (ad hoc by default).
codesign --force --deep --preserve-metadata=entitlements,requirements,flags --sign "${SKYBATTLE_MAC_SIGNING_IDENTITY:--}" "$mac"
codesign --verify --deep --strict "$mac"

(
    cd -- "$work/web/frontend/admin"
    npm ci
    npm run build
)
dotnet publish "$work/web/backend/SkyBattle3D.Api" -c Release -r linux-x64 \
    --self-contained -p:DebugSymbols=false -p:DebugType=none \
    -warnaserror:NU1903,NU1904 -o "$api"
test -x "$api/SkyBattle3D.Api"
test -s "$api/libhostfxr.so"
test -s "$api/wwwroot/admin/index.html"
test -s "$api/Migrations/003_PlayerDevices.sqlserver.sql"
for provider in sqlserver sqlite; do
    test -s "$api/Migrations/004_TrainingLaserStats.$provider.sql" ||
        fail "Missing training laser migration for $provider."
    test -s "$api/Migrations/005_RocketCatalog.$provider.sql" ||
        fail "Missing rocket catalog migration for $provider."
    test -s "$api/Migrations/006_HeavyAircraft.$provider.sql" ||
        fail "Missing heavy aircraft migration for $provider."
    test -s "$api/Migrations/007_DesktopAutoApproval.$provider.sql" ||
        fail "Missing desktop approval migration for $provider."
    test -s "$api/Migrations/008_WarshipBalance.$provider.sql" ||
        fail "Missing warship balance migration for $provider."
    test -s "$api/Migrations/010_PaymentOrders.$provider.sql" || fail "Missing payment order migration for $provider."
    test -s "$api/Migrations/012_GameNotices.$provider.sql" || fail "Missing game notice migration for $provider."
    test -s "$api/Migrations/013_ClientVersions.$provider.sql" || fail "Missing client version migration for $provider."
    test -s "$api/Migrations/009_DiamondsAndPromotions.$provider.sql" ||
        fail "Missing diamonds and promotions migration for $provider."
done

forbidden=$(find "$mac" "$windows" "$game" "$survival" "$api" -type f \( \
    -name '*.cs' -o -name '*.pdb' -o -name '*.js.map' -o -name '*.env' -o -name '*.env.*' \
    -o -name '*.pem' -o -name '*.pfx' -o -name '*.p12' -o -name '*.key' \
    -o -name 'client_secret*.json' -o -name 'game-db.local.txt' -o -name 'secrets.json' \
    -o -name '*.sqlite' -o -name '*.db' \) -print -quit)
[[ -z $forbidden ]] || fail "Unexpected file in release output: ${forbidden##*/}"

ditto -c -k --keepParent "$mac" "$output/$client_folder/SkyBattle3D-$version-macOS.zip"
(cd -- "$work/windows" && zip -q -r "$output/$client_folder/SkyBattle3D-$version-windows-x64.zip" SkyBattle3D)
LC_CTYPE=UTF-8 makensis -V2 \
    -DAPP_VERSION="$version" \
    -DSOURCE_DIR="$windows" \
    -DICON_FILE="$project_dir/assets/icons/app_icon.ico" \
    -DOUT_FILE="$output/$client_folder/SkyBattle3D-$version-windows-x64-Setup.exe" \
    "$script_dir/windows-installer.nsi"
test -s "$output/$client_folder/SkyBattle3D-$version-windows-x64-Setup.exe"
dotnet run --project "$source_dir/backend/SkyBattle3D.Updater" -c Release -- manifest "$version" \
    "$output/$client_folder" "$signing_key" "$output/$client_folder/SkyBattle3D-$version.update.json" "${SKYBATTLE_RELEASE_TAG:-v$version}"
COPYFILE_DISABLE=1 tar -czf "$output/internal/SkyBattle3D-$version-api-linux-x64.tar.gz" -C "$api" .
COPYFILE_DISABLE=1 tar -czf "$output/internal/SkyBattle3D-$version-server-linux-x64.tar.gz" -C "$game" .
COPYFILE_DISABLE=1 tar -czf "$output/internal/SkyBattle3D-$version-survival-linux-x64.tar.gz" -C "$survival" .
(cd -- "$output/$client_folder" && shasum -a 256 ./*.zip ./*-Setup.exe > SHA256SUMS)
(cd -- "$output/internal" && shasum -a 256 ./*.tar.gz > SHA256SUMS)

# A completed release directory is nonempty, so rename cannot replace it.
python3 -c 'import os, sys; os.rename(sys.argv[1], sys.argv[2])' "$output" "$release"
printf 'Release packages: %s\n' "$release"
