#!/usr/bin/env bash
set -euo pipefail
package=com.drivebench.controller.preview
dir="$(mktemp -d "$RUNNER_TEMP/enrollment.XXXXXXXX")"
evidence="$RUNNER_TEMP/enrollment-evidence"
mkdir -p "$evidence"
dotnet tests/DriveBench.NetworkTests/bin/Release/net10.0/DriveBench.NetworkTests.dll --android-enrollment "$dir" > "$evidence/store.txt" 2>&1 &
peer=$!
trap 'kill "$peer" 2>/dev/null || true' EXIT
adb shell settings put secure immersive_mode_confirmations confirmed
adb shell settings put global hide_error_dialogs 1
adb install "$RUNNER_TEMP/accepted-android/DriveBench-Android-0.3.71-local-wifi.apk"
adb install -t "$RUNNER_TEMP/enrollment-instrumentation.apk"
for pass in 1 2 3; do
  for attempt in {1..25}; do
    if [[ -s "$dir/invitation-$pass" ]]; then break; fi
    sleep 1
  done
  test -s "$dir/invitation-$pass"
  pairing="$(cat "$dir/invitation-$pass")"
  echo "::add-mask::$pairing"
  timeout 65 adb shell am instrument -w -r -e pairing "'$pairing'" -e enrollment_pass "$pass" \
    "$package.test/com.drivebench.controller.ConnectionLifecycleSmoke" | tee "$evidence/pass-$pass.txt"
  if ! grep -Fq 'PASS DriveBench runtime connection lifecycle' "$evidence/pass-$pass.txt"; then
    printf '::error title=Existing Android enrollment::%s\n' "$(grep -F 'FAIL DriveBench' "$evidence/pass-$pass.txt" | head -1)"
    exit 1
  fi
  touch "$dir/complete-$pass"
done
if ! wait "$peer"; then
  printf '::error title=Enrollment peer::%s\n' "$(grep -F 'Unhandled exception' "$evidence/store.txt" | head -1)"
  exit 1
fi
while IFS= read -r line; do printf '::notice title=Preserved signed APK::%s\n' "$line"; done < "$evidence/store.txt"
