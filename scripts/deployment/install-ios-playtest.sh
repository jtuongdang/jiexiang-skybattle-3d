#!/usr/bin/env bash
# Sign the existing iPhone playtest build, install it on the device, and optionally launch it.
set -euo pipefail
if [[ $# -lt 2 || $# -gt 3 || ! $1 =~ ^[A-Z0-9]{10}$ || ! $2 =~ ^[a-fA-F0-9-]{20,64}$ || ( $# == 3 && $3 != --no-launch ) ]]; then
    echo "Usage: $0 APPLE_TEAM_ID IPHONE_UDID [--no-launch]" >&2
    exit 2
fi
team=$1
device=$2
project_dir=$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/../.." && pwd)
output=${SKYBATTLE_IOS_OUTPUT:-"$project_dir/builds/ios-playtest"}
app="$output/DerivedData/Build/Products/Debug-iphoneos/SkyBattleMobile.app"
export DEVELOPER_DIR=${DEVELOPER_DIR:-/Applications/Xcode.app/Contents/Developer}
export DOTNET_PROCESSOR_COUNT=1
test -d "$output/xcode/SkyBattleMobile.xcodeproj"
test -s "$output/export.log"
if rg --quiet '(^|[[:space:]])(ERROR|SCRIPT ERROR):' "$output/export.log"; then
    printf 'Cannot install: the latest Godot export failed. Repackage successfully first.\n' >&2
    exit 1
fi
test -s "$output/xcode/SkyBattleMobile/dylibs/ExportRelease/SkyBattle3D_aot.xcframework/ios-arm64/SkyBattle3D.framework/SkyBattle3D"
xcodebuild -project "$output/xcode/SkyBattleMobile.xcodeproj" -scheme SkyBattleMobile \
    -configuration Debug -destination "id=$device" -derivedDataPath "$output/DerivedData" \
    -allowProvisioningUpdates -allowProvisioningDeviceRegistration -jobs 1 \
    "DEVELOPMENT_TEAM=$team" 'CODE_SIGN_IDENTITY=Apple Development' \
    CODE_SIGN_STYLE=Automatic CODE_SIGNING_ALLOWED=YES build > "$output/signing-build.log" 2>&1
codesign --verify --deep --strict "$app"
xcrun devicectl device install app --device "$device" "$app" --json-output "$output/install-result.json"
if [[ ${3:-} != --no-launch ]]; then
    xcrun devicectl device process launch --device "$device" \
        com.jiexiangtech.skybattle3d.mobileplaytest --json-output "$output/launch-result.json"
    printf 'iPhone playtest installed and launch requested.\n'
else
    printf 'iPhone playtest installed. App left closed for later testing.\n'
fi
