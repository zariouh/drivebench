#!/usr/bin/env bash
set -euo pipefail
candidate="$RUNNER_TEMP/android-candidate/DriveBench-Android-0.3.69-multi-transport.apk"
package=com.drivebench.controller.preview
adb install "$RUNNER_TEMP/android-reference.apk"
adb shell am start -W -n "$package/com.drivebench.controller.MainActivity"
adb install -r "$candidate"
adb install -t "$RUNNER_TEMP/connection-fixture.apk"
adb shell input keyevent KEYCODE_WAKEUP
adb shell wm dismiss-keyguard
adb shell pm grant "$package" android.permission.POST_NOTIFICATIONS
adb shell am instrument -w -e connection_screenshots true \
  "$package.test/com.drivebench.controller.ConnectionLifecycleSmoke" | tee "$RUNNER_TEMP/android-ui/instrumentation.txt"
grep -Fq 'PASS DriveBench runtime connection lifecycle' "$RUNNER_TEMP/android-ui/instrumentation.txt"
for state in usb-only wifi-only both unavailable; do
  adb pull "/data/local/tmp/drivebench-$state.png" "$RUNNER_TEMP/android-ui/$state.png"
  test -s "$RUNNER_TEMP/android-ui/$state.png"
done
