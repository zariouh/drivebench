#!/usr/bin/env bash
set -euo pipefail
candidate="$RUNNER_TEMP/android-candidate/DriveBench-Android-0.3.69-multi-transport.apk"
package=com.drivebench.controller.preview
# The emulator has no user to acknowledge Android’s one-time immersive-mode education dialog.
adb shell settings put secure immersive_mode_confirmations confirmed
adb shell settings put global hide_error_dialogs 1
adb shell am force-stop com.google.android.apps.nexuslauncher || true
adb install "$RUNNER_TEMP/android-reference.apk"
adb install -r "$candidate"
printf '::notice title=Android in-place upgrade::Installed version code 80 over Phase 10 code 78 on API 35\n'
adb install -t "$RUNNER_TEMP/connection-fixture.apk"
adb shell input keyevent KEYCODE_WAKEUP
adb shell wm dismiss-keyguard
adb shell pm grant "$package" android.permission.POST_NOTIFICATIONS
adb shell 'rm -f /data/local/tmp/drivebench-*-ready /data/local/tmp/drivebench-*-captured'
timeout 100s adb shell am instrument -w -e connection_screenshots true \
  "$package.test/com.drivebench.controller.ConnectionLifecycleSmoke" > "$RUNNER_TEMP/android-ui/instrumentation.txt" &
fixture_pid=$!
trap 'kill "$fixture_pid" 2>/dev/null || true' EXIT
for state in usb-only wifi-only both unavailable; do
  ready=false
  for ((attempt=0; attempt < 100; attempt++)); do
    if adb shell test -f "/data/local/tmp/drivebench-$state-ready"; then ready=true; break; fi
    if ! kill -0 "$fixture_pid" 2>/dev/null; then break; fi
    sleep 0.15
  done
  if ! "$ready"; then break; fi
  file="$RUNNER_TEMP/android-ui/$state.png"
  if ! timeout 15s adb exec-out screencap -p > "$file"; then
    timeout 15s adb shell screencap -p "/data/local/tmp/drivebench-$state.png"
    adb pull "/data/local/tmp/drivebench-$state.png" "$file"
  fi
  adb shell touch "/data/local/tmp/drivebench-$state-captured"
  python3 - "$RUNNER_TEMP/android-ui/$state.png" "$state" <<'PYSCREEN'
from pathlib import Path
from struct import unpack
import sys
png = Path(sys.argv[1]).read_bytes()
assert png.startswith(b"\x89PNG\r\n\x1a\n")
width, height = unpack(">II", png[16:24])
assert width > height and height >= 360
print(f"::notice title=Landscape screenshot::{sys.argv[2]} {width}×{height}, {len(png)} bytes")
PYSCREEN
done
wait "$fixture_pid" || true
cat "$RUNNER_TEMP/android-ui/instrumentation.txt"
if ! grep -Fq 'PASS DriveBench runtime connection lifecycle' "$RUNNER_TEMP/android-ui/instrumentation.txt"; then
  detail=$(grep -E 'FAIL DriveBench|INSTRUMENTATION_(FAILED|ABORTED|CODE)' "$RUNNER_TEMP/android-ui/instrumentation.txt" | head -2 | tr '\n' ' ' || true)
  printf '::error title=Android landscape fixture::%s\n' "$detail"
  exit 1
fi
for state in usb-only wifi-only both unavailable; do test -s "$RUNNER_TEMP/android-ui/$state.png"; done

# Isolate the visual fixtures from the real authenticated Wi-Fi lifecycle test.
adb shell pm clear "$package"
adb shell pm grant "$package" android.permission.POST_NOTIFICATIONS
peer="$RUNNER_TEMP/android-ui"
mkdir -p "$RUNNER_TEMP/android-peer-state"
state="$RUNNER_TEMP/android-peer-state"
dotnet "$RUNNER_TEMP/android-peer/DriveBench.NetworkTests.dll" --android-art-lifecycle-peer \
  "$state/invite" "$state/finished" > "$peer/transport-peer.txt" 2>&1 &
peer_pid=$!
trap 'kill "$peer_pid" 2>/dev/null || true' EXIT
for ((attempt=0; attempt < 50; attempt++)); do
  test -s "$state/invite" && break
  kill -0 "$peer_pid"
  sleep 0.2
done
test -s "$state/invite"
# Pass the URI as a single shell argument. Keep the invitation out of published results.
timeout 130s adb shell "am instrument -w -e network_fixture emulator -e pairing '$(cat "$state/invite")' '$package.test/com.drivebench.controller.ConnectionLifecycleSmoke'" |
  tee "$peer/connection-lifecycle.txt"
if ! grep -Fq 'PASS DriveBench runtime connection lifecycle' "$peer/connection-lifecycle.txt"; then
  detail=$(grep -E 'FAIL DriveBench|INSTRUMENTATION_(FAILED|ABORTED|CODE)' "$peer/connection-lifecycle.txt" | head -2 | tr '\n' ' ' || true)
  printf '::error title=Android authenticated lifecycle::%s\n' "$detail"
  exit 1
fi
touch "$state/finished"
wait "$peer_pid"
