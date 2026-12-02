#!/usr/bin/env bash
# Export a separate offline mobile prototype and build an unsigned iPhone app.
# Signing and USB installation happen later in Xcode with the owner's Apple account.
set -euo pipefail
# Keep export/compiler work gentle on a laptop.
export DOTNET_PROCESSOR_COUNT=${DOTNET_PROCESSOR_COUNT:-1}
export MSBUILDMAXCPUCOUNT=1
project_dir=$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/../.." && pwd)
: "${GODOT_BIN:?Set GODOT_BIN to the Godot 4.7.2 .NET executable}"
export DEVELOPER_DIR=${DEVELOPER_DIR:-/Applications/Xcode.app/Contents/Developer}
xcodebuild -version
output=${SKYBATTLE_IOS_OUTPUT:-"$project_dir/builds/ios-playtest"}
source_dir="$output/project"
mkdir -p "$source_dir" "$output/xcode"
exclude=(--exclude='bin/' --exclude='obj/' --exclude='node_modules/' --exclude='__pycache__/' --exclude='.DS_Store' --exclude='*.env' --exclude='*.env.*' --exclude='*.pem' --exclude='*.key' --exclude='*.pfx' --exclude='*.p12' --exclude='*.db*' --exclude='*.sqlite*' --exclude='client_secret*.json' --exclude='credentials.json' --exclude='secrets.json' --exclude='override.cfg' --exclude='*.zip' --exclude='/scripts/deployment/' --exclude='/scripts/asset_tools/')
rsync -rlt --safe-links "${exclude[@]}" "$project_dir/assets" "$project_dir/resources" "$project_dir/scenes" "$project_dir/scripts" "$project_dir/shaders" "$project_dir/SkyBattle3D.csproj" "$source_dir/"
cp "$project_dir/project.godot" "$source_dir/project.godot"
# The bootstrap and feature are confined to this export; desktop entry/auth is untouched.
cat >> "$source_dir/project.godot" <<'CFG'

[application]
run/main_scene="res://scenes/mobile/MobilePlaytest.tscn"
config/name="SkyBattle Mobile Playtest"

[display]
window/handheld/orientation=0
window/size/viewport_width=1920
window/size/viewport_height=900
window/stretch/mode="canvas_items"
window/stretch/aspect="expand"

[rendering]
renderer/rendering_method="mobile"
renderer/rendering_method.mobile="mobile"
rendering_device/driver.ios="metal"
anti_aliasing/quality/msaa_3d=0
textures/default_filters/use_nearest_mipmap_filter=false

[input_devices]
pointing/emulate_mouse_from_touch=false
pointing/emulate_touch_from_mouse=false
CFG
# Online/account access is opt-in; the offline milestone remains the default.
if [[ ${SKYBATTLE_MOBILE_ONLINE:-0} == 1 ]]; then
    python3 - "$source_dir/project.godot" <<'PYCONFIG'
import json, os, pathlib, urllib.parse, re
api=os.environ.get('SKYBATTLE_MOBILE_API_URL','https://jiexiang-skybattle.eastasia.cloudapp.azure.com').rstrip('/')
host=os.environ.get('SKYBATTLE_MOBILE_GAME_HOST','jiexiang-skybattle.eastasia.cloudapp.azure.com')
uri=urllib.parse.urlparse(api)
if uri.scheme!='https' or not uri.hostname or uri.username or uri.password or uri.query or uri.fragment:
    raise SystemExit('Mobile account API must be an HTTPS base URL without credentials.')
if not host or any(not(c.isascii() and (c.isalnum() or c in '.-:')) for c in host):
    raise SystemExit('Invalid mobile game host.')
release=os.environ.get('SKYBATTLE_MOBILE_RELEASE_VERSION','1.1.0')
if not re.fullmatch(r'(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)(-[a-zA-Z0-9.-]+)?',release):
    raise SystemExit('Invalid mobile release version.')
with pathlib.Path(__import__('sys').argv[1]).open('a') as file:
    file.write('\n[skybattle]\nmobile/online_enabled=true\nnetwork/api_url='+json.dumps(api)+'\nnetwork/game_host='+json.dumps(host)+'\nrelease/version='+json.dumps(release)+'\n')
PYCONFIG
fi
# 0000000000 is an unsigned-export placeholder, not a signing team. Override when available.
team=${SKYBATTLE_APPLE_TEAM_ID:-0000000000}
[[ $team =~ ^[A-Z0-9]{10}$ ]] || { echo 'Apple Team ID must have 10 uppercase letters/digits.' >&2; exit 1; }
cat > "$source_dir/export_presets.cfg" <<CFG
[preset.0]
name="iOS Offline Playtest"
platform="iOS"
runnable=true
custom_features="mobile_playtest"
export_filter="all_resources"
include_filter="assets/rockets/catalog.json"
exclude_filter="assets/world/azure_coast/*, scenes/flight/AzureCoastFlightScene.tscn, shaders/AzureCoast*.gdshader, backend/*, frontend/*, docs/*, builds/*, artwork/*, *.md, *.txt, *.log, *.env, *.env.*, *.pem, *.key, *.pfx, *.p12, *.db, *.sqlite, client_secret*.json, scripts/deployment/*, scripts/asset_tools/*"
script_export_mode=2
[preset.0.options]
application/app_store_team_id="$team"
application/bundle_identifier="com.jiexiangtech.skybattle3d.mobileplaytest"
application/export_project_only=true
application/delete_old_export_files_unconditionally=true
application/min_ios_version="16.0"
application/short_version="1.1.0"
application/version="1.1.0"
application/targeted_device_family=0
architectures/arm64=true
capabilities/performance_gaming_tier=false
dotnet/include_scripts_content=false
CFG
(
    cd "$source_dir"
    cat > Directory.Build.props <<'XML'
<Project><PropertyGroup><IlcSingleThreaded>true</IlcSingleThreaded><UseSharedCompilation>false</UseSharedCompilation></PropertyGroup></Project>
XML
    if [[ ! -f SkyBattle3D.sln ]]; then
        dotnet new sln --format sln --name SkyBattle3D
        dotnet sln SkyBattle3D.sln add SkyBattle3D.csproj
    fi
)
"$GODOT_BIN" --headless --path "$source_dir" --editor --import > "$output/import.log" 2>&1
if rg --quiet '^(ERROR|SCRIPT ERROR):' "$output/import.log"; then tail -n 40 "$output/import.log"; exit 1; fi
"$GODOT_BIN" --headless --path "$source_dir" --export-release 'iOS Offline Playtest' "$output/xcode/SkyBattleMobile.xcodeproj" > "$output/export.log" 2>&1
if rg --quiet '^(ERROR|SCRIPT ERROR):' "$output/export.log"; then tail -n 40 "$output/export.log"; exit 1; fi
python3 - "$output/xcode/SkyBattleMobile/SkyBattleMobile-Info.plist" \
    "$output/xcode/PrivacyInfo.xcprivacy" "${SKYBATTLE_MOBILE_ONLINE:-0}" <<'PYPLIST'
import pathlib, plistlib, sys

path = pathlib.Path(sys.argv[1])
with path.open("rb") as source:
    plist = plistlib.load(source)
# Godot's template emits empty placeholders for device capabilities this project does not request.
for key in ("NSCameraUsageDescription", "NSMicrophoneUsageDescription", "NSPhotoLibraryUsageDescription"):
    if key in plist and not plist[key].strip():
        del plist[key]
with path.open("wb") as target:
    plistlib.dump(plist, target, sort_keys=False)

if sys.argv[3] == "1":
    manifest_path = pathlib.Path(sys.argv[2])
    with manifest_path.open("rb") as source:
        manifest = plistlib.load(source)
    app_data_types = ("EmailAddress", "UserID", "DeviceID", "GameplayContent", "OtherDiagnosticData")
    existing = {
        item["NSPrivacyCollectedDataType"]: item
        for item in manifest.get("NSPrivacyCollectedDataTypes", [])
    }
    for data_type in app_data_types:
        key = "NSPrivacyCollectedDataType" + data_type
        existing[key] = {
            "NSPrivacyCollectedDataType": key,
            "NSPrivacyCollectedDataTypeLinked": True,
            "NSPrivacyCollectedDataTypeTracking": False,
            "NSPrivacyCollectedDataTypePurposes": ["NSPrivacyCollectedDataTypePurposeAppFunctionality"],
        }
    manifest["NSPrivacyCollectedDataTypes"] = list(existing.values())
    with manifest_path.open("wb") as target:
        plistlib.dump(manifest, target, sort_keys=False)
PYPLIST
xcodebuild -project "$output/xcode/SkyBattleMobile.xcodeproj" -scheme SkyBattleMobile -configuration Debug -destination 'generic/platform=iOS' -derivedDataPath "$output/DerivedData" CODE_SIGNING_ALLOWED=NO -jobs 1 build > "$output/xcode-build.log" 2>&1
printf 'Unsigned iPhone app: %s\nXcode project: %s\n' "$output/DerivedData/Build/Products/Debug-iphoneos/SkyBattleMobile.app" "$output/xcode/SkyBattleMobile.xcodeproj"
