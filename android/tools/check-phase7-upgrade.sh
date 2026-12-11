#!/usr/bin/env bash
set -Eeuo pipefail
phase=setup
trap 'printf "::error title=APK upgrade smoke::%s failed at line %s\n" "$phase" "$LINENO"' ERR
package=com.drivebench.controller.preview
baseline="$RUNNER_TEMP/phase7b4-reference.apk"
candidate="$RUNNER_TEMP/phase7b4/DriveBench-Android-0.3.66-feedback-precision.apk"
restore="$RUNNER_TEMP/phase7b4/DriveBench-Android-0.3.65-gravity-feedback-restore.apk"

candidate_code=74
candidate_version=0.3.66-feedback-precision
restore_code=75
restore_version=0.3.65-gravity-feedback-restore
if [[ ${1:-} == phase8b ]]; then
  baseline="$RUNNER_TEMP/phase8b-reference.apk"
  candidate="$RUNNER_TEMP/phase8b/DriveBench-Android-0.3.67-posture-reacquisition.apk"
  restore="$RUNNER_TEMP/phase8b/DriveBench-Android-0.3.66-feedback-precision-restore.apk"
  candidate_code=76
  candidate_version=0.3.67-posture-reacquisition
  restore_code=77
  restore_version=0.3.66-feedback-precision-restore
elif [[ ${1:-} == phase10 ]]; then
  baseline="$RUNNER_TEMP/phase10-reference.apk"
  candidate="$RUNNER_TEMP/phase10/DriveBench-Android-0.3.68-android-allocations.apk"
  restore="$RUNNER_TEMP/phase10/DriveBench-Android-0.3.67-posture-reacquisition-restore.apk"
  candidate_code=78
  candidate_version=0.3.68-android-allocations
  restore_code=79
  restore_version=0.3.67-posture-reacquisition-restore
fi

phase='install published baseline'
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

check_update "$candidate" "$candidate_code" "$candidate_version"
check_update "$restore" "$restore_code" "$restore_version"
