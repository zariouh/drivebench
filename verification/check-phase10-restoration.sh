#!/usr/bin/env bash
set -Eeuo pipefail
phase='emulator setup'
trap 'printf "::error title=Phase 10 restoration::%s failed at line %s\n" "$phase" "$LINENO"' ERR
package=com.drivebench.controller.preview
marker="/data/user/0/$package/files/restoration-verification.txt"

adb shell settings put secure immersive_mode_confirmations confirmed
adb shell settings put global hide_error_dialogs 1
adb root
adb wait-for-device
test "$(adb shell id -u | tr -d '\r')" = 0

get_identity() {
  adb shell dumpsys package "$package" | tr -d '\r' |
    awk '/^[[:space:]]*(dataDir|appId|userId|firstInstallTime)=/ && !seen[$1]++ { print }' |
    sed 's/^[[:space:]]*//' | sort -u
}
check_version() {
  local info
  info="$(adb shell dumpsys package "$package")"
  grep -Fq "versionCode=$1 " <<< "$info"
  grep -Fq "versionName=$2" <<< "$info"
}

phase='install and identify the exact version code 80 candidate'
adb install "$RUNNER_TEMP/installed-candidate/DriveBench-Android-0.3.69-multi-transport.apk"
check_version 80 0.3.69-multi-transport
identity="$(get_identity)"
grep -q '^dataDir=' <<< "$identity"
grep -Eq '^(appId|userId)=' <<< "$identity"
grep -q '^firstInstallTime=' <<< "$identity"
owner="$(adb shell stat -c '%u:%g' "/data/user/0/$package" | tr -d '\r')"
adb shell "mkdir -p '/data/user/0/$package/files' && chown '$owner' '/data/user/0/$package/files' && printf 'phase10-restoration-test' > '$marker' && chown '$owner' '$marker'"
original_marker="$(adb shell stat -c '%i:%u:%g' "$marker" | tr -d '\r')"

phase='install Phase 10 restoration in place'
adb install -r "$RUNNER_TEMP/restoration/$RESTORATION_APK"
check_version 81 0.3.68-android-allocations
test "$(get_identity)" = "$identity"
test "$(adb shell stat -c '%i:%u:%g' "$marker" | tr -d '\r')" = "$original_marker"
test "$(adb shell cat "$marker" | tr -d '\r')" = phase10-restoration-test

phase='launch the restored Phase 10 application'
launch="$(adb shell am start -W -n "$package/com.drivebench.controller.MainActivity")"
grep -Fq 'Status: ok' <<< "$launch"
test -n "$(adb shell pidof "$package")"
test "$(adb shell cat "$marker" | tr -d '\r')" = phase10-restoration-test
message='Installed exact candidate code 80 and then signed Phase 10 code 81 using adb install -r. Restored app launched with the same app ID, data directory, first-install time and app-owned private file.'
printf '%s\n' "$message" | tee "$RUNNER_TEMP/restoration/VERIFICATION.txt"
printf '::notice title=In-place Phase 10 restoration::%s\n' "$message"
