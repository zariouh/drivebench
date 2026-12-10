#!/usr/bin/env bash
set -Eeuo pipefail
phase=setup
trap 'printf "::error title=APK upgrade smoke::%s failed at line %s\n" "$phase" "$LINENO"' ERR
package=com.drivebench.controller.preview
baseline="$RUNNER_TEMP/phase7b2-reference.apk"
candidate="$RUNNER_TEMP/phase7b2/DriveBench-Android-0.3.64-gyro-input.apk"
restore="$RUNNER_TEMP/phase7b2/DriveBench-Android-0.3.63-input-diagnostics-restore.apk"

phase='install published version 68'
adb install "$baseline"
package_identity() {
  adb shell dumpsys package "$package" | tr -d '\r' |
    awk '/^[[:space:]]*(dataDir|appId|userId|firstInstallTime)=/ &&
          !seen[$1]++ { print }' |
    sed 's/^[[:space:]]*//' | sort -u
}
original_identity="$(package_identity)"
grep -q '^dataDir=' <<< "$original_identity"
grep -Eq '^(appId|userId)=' <<< "$original_identity"
grep -q '^firstInstallTime=' <<< "$original_identity"

check_update() {
  local apk="$1" code="$2" version="$3"
  phase="install version $code in place"
  adb install -r "$apk"
  phase="verify version $code and original installation identity"
  local info launch
  info="$(adb shell dumpsys package "$package")"
  grep -Fq "versionCode=$code " <<< "$info"
  grep -Fq "versionName=$version" <<< "$info"
  test "$(package_identity)" = "$original_identity"

  phase="launch version $code"
  launch="$(adb shell am start -W -n "$package/com.drivebench.controller.MainActivity")"
  grep -Fq 'Status: ok' <<< "$launch"
  adb shell am force-stop "$package"
  printf '::notice title=In-place APK verification::%s (%s) launched with the original app ID, private data directory and first-install time\n' "$version" "$code"
}

check_update "$candidate" 70 0.3.64-gyro-input
check_update "$restore" 71 0.3.63-input-diagnostics-restore
