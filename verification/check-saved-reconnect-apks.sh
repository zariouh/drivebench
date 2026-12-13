#!/usr/bin/env bash
set -euo pipefail
package=com.drivebench.controller.preview
test_package="$package.test"
activity="$package/com.drivebench.controller.MainActivity"
vault="/data/user/0/$package/no_backup/trusted-pc-v2.bin"
evidence="$RUNNER_TEMP/android-evidence"
fixture="$(mktemp -d "$RUNNER_TEMP/transport.XXXXXXXX")"
mkdir -p "$evidence"
peer_mode=--android-art-lifecycle-peer
test_args=()
if [[ "${WIFI_STABILITY:-0}" == 1 ]]; then
  peer_mode=--android-wifi-lifecycle-peer
  test_args=(-e wifi_stability true)
fi
dotnet tests/DriveBench.NetworkTests/bin/Release/net10.0/DriveBench.NetworkTests.dll \
  "$peer_mode" "$fixture/invitation" "$fixture/finish" > "$evidence/transport.log" 2>&1 &
peer=$!
trap 'kill "$peer" 2>/dev/null || true; adb logcat -d -t 1800 > "$evidence/logcat.txt" 2>/dev/null || true' EXIT

adb shell settings put secure immersive_mode_confirmations confirmed
adb shell settings put global hide_error_dialogs 1
adb shell am force-stop com.google.android.apps.nexuslauncher || true
adb root
adb wait-for-device
test "$(adb shell id -u | tr -d '\r')" = 0

adb install "$RUNNER_TEMP/candidate/$CANDIDATE_APK"
adb install -t "$RUNNER_TEMP/reconnect-instrumentation.apk"
for attempt in {1..25}; do
  if [[ -s "$fixture/invitation" ]]; then break; fi
  sleep 1
done
test -s "$fixture/invitation"
pairing="$(cat "$fixture/invitation")"
echo "::add-mask::$pairing"
timeout 150 adb shell am instrument -w -r -e pairing "'$pairing'" -e network_fixture emulator "${test_args[@]}" \
  "$test_package/com.drivebench.controller.ConnectionLifecycleSmoke" | tee "$evidence/lifecycle.txt"
if ! grep -Fq 'PASS DriveBench runtime connection lifecycle' "$evidence/lifecycle.txt"; then
  printf '::error title=Signed Android lifecycle::%s\n' "$(grep -F 'FAIL DriveBench' "$evidence/lifecycle.txt" | head -1)"
  exit 1
fi
touch "$fixture/finish"
if ! wait "$peer"; then
  printf '::error title=Android transport fixture::%s\n' "$(grep 'Unhandled exception' "$evidence/transport.log" | head -1)"
  exit 1
fi
grep -Fq 'verified authenticated input' "$evidence/transport.log"

# Verify the real encrypted pairing file survives the update alongside Android's app identity.
identity() {
  adb shell dumpsys package "$package" | tr -d '\r' |
    grep -E '^[[:space:]]*(dataDir|appId|userId|firstInstallTime)=' | sort -u
}
before="$(identity)"
grep -q 'dataDir=' <<< "$before"
grep -q 'firstInstallTime=' <<< "$before"
adb shell dumpsys package "$package" | grep "versionCode=${CANDIDATE_VERSION_CODE:-82} "
vault_before="$(adb shell sha256sum "$vault" | tr -d '\r')"
grep -Eq '^[0-9a-f]{64} ' <<< "$vault_before"
adb install -r "$RUNNER_TEMP/restoration/$RESTORATION_APK"
adb shell dumpsys package "$package" | grep "versionCode=${ROLLBACK_VERSION_CODE:-83} "
test "$(identity)" = "$before"
test "$(adb shell sha256sum "$vault" | tr -d '\r')" = "$vault_before"
adb shell am start -W -n "$activity" | tee "$evidence/restoration-launch.txt"
grep -Fq 'Status: ok' "$evidence/restoration-launch.txt"
test -n "$(adb shell pidof "$package")"
verification="Code ${ROLLBACK_VERSION_CODE:-83} upgraded signed code ${CANDIDATE_VERSION_CODE:-82} in place. App identity and the encrypted pairing file were preserved. The restoration APK launched successfully."
printf '%s\n' "$verification" | tee "$RUNNER_TEMP/restoration/VERIFICATION.txt"
printf '::notice title=Android restoration::%s\n' "$verification"
