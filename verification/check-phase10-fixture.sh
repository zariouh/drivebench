#!/usr/bin/env bash
set -euo pipefail
fixture="$(mktemp -d "$RUNNER_TEMP/phase10-transport.XXXXXXXX")"
DRIVEBENCH_FEEDBACK_MODE=dedicated dotnet tests/DriveBench.NetworkTests/bin/Release/net10.0/DriveBench.NetworkTests.dll \
  --android-art-lifecycle-peer "$fixture/invitation" "$fixture/finish" > "$fixture/transport.log" 2>&1 &
peer=$!
trap 'kill "$peer" 2>/dev/null || true' EXIT
adb shell settings put secure immersive_mode_confirmations confirmed
adb shell settings put global hide_error_dialogs 1
adb shell am force-stop com.google.android.apps.nexuslauncher || true
adb install "$RUNNER_TEMP/rollback/DriveBench-Android-0.3.68-Phase10-Restoration-83.apk"
adb install -t "$RUNNER_TEMP/phase10-test.apk"
for attempt in {1..25}; do
  if [[ -s "$fixture/invitation" ]]; then break; fi
  sleep 1
done
pairing="$(cat "$fixture/invitation")"
echo "::add-mask::$pairing"
timeout 150 adb shell am instrument -w -r -e pairing "'$pairing'" -e network_fixture emulator \
  com.drivebench.controller.preview.test/com.drivebench.controller.ConnectionLifecycleSmoke | tee "$fixture/lifecycle.log"
status="$(grep -E 'PASS DriveBench|FAIL DriveBench' "$fixture/lifecycle.log" | head -1 || true)"
printf '::notice title=Exact Phase 10 lifecycle::%s\n' "$status"
touch "$fixture/finish"
if ! wait "$peer"; then
    printf '::error title=Exact Phase 10 transport fixture::%s\n' "$(grep -F 'Unhandled exception.' "$fixture/transport.log" | head -1)"
    exit 1
fi
printf '::notice title=Exact Phase 10 transport fixture::%s\n' "$(grep -F 'verified authenticated input' "$fixture/transport.log")"
grep -Fq 'PASS DriveBench runtime connection lifecycle' "$fixture/lifecycle.log"
