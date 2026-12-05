#!/usr/bin/env bash
set -euo pipefail
package=com.drivebench.controller.preview
candidate="$RUNNER_TEMP/drivebench-phase6/DriveBench-Android-0.3.61-phase6.apk"
restoration="$RUNNER_TEMP/drivebench-phase6-restoration/DriveBench-Android-0.3.60-minimal-restore.apk"
[[ $(adb get-serialno) == emulator-* ]]
adb install "$RUNNER_TEMP/drivebench-reference.apk"
# Retain a marker in the old signed app's private directory. Only the debuggable original allows run-as.
adb shell run-as "$package" mkdir -p files
adb shell "run-as '$package' sh -c 'echo phase6-upgrade-marker > files/phase6-upgrade-marker'"
identity() {
  adb shell dumpsys package "$package" | tr -d '\r' | awk "/^[[:space:]]*($1)=/ && !found++ { print }"
}
old_data=$(identity dataDir)
old_uid=$(identity 'appId|userId')
old_install=$(identity firstInstallTime)
[[ -n $old_data && -n $old_uid && -n $old_install ]]
adb install -r "$candidate"
test "$old_data" = "$(identity dataDir)"
test "$old_uid" = "$(identity 'appId|userId')"
test "$old_install" = "$(identity firstInstallTime)"
state="$RUNNER_TEMP/drivebench-phase6/installed-package.txt"
adb shell dumpsys package "$package" > "$state"
grep -Fq 'versionCode=64' "$state"
grep -Fq 'versionName=0.3.61-phase6' "$state"
if grep -E 'pkgFlags=|^[[:space:]]*flags=\[' "$state" | grep -q DEBUGGABLE; then exit 1; fi
if adb shell run-as "$package" id >/dev/null 2>&1; then exit 1; fi
adb shell am start -W -n "$package/com.drivebench.controller.MainActivity" | tee "$RUNNER_TEMP/drivebench-phase6/upgrade-launch.txt"
grep -Fq 'Status: ok' "$RUNNER_TEMP/drivebench-phase6/upgrade-launch.txt"
adb install -r "$restoration"
test "$old_data" = "$(identity dataDir)"
test "$old_uid" = "$(identity 'appId|userId')"
test "$old_install" = "$(identity firstInstallTime)"
test "$(adb shell run-as "$package" cat files/phase6-upgrade-marker | tr -d '\r')" = phase6-upgrade-marker
printf '::notice title=Phase 6 signed upgrade::API 35 accepted versions 63 to 64 to 65, preserved app identity and private data, launched the candidate cockpit, and denied run-as in the candidate.\n'
