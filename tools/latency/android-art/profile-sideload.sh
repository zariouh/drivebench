#!/usr/bin/env bash
set -euo pipefail

out="$RUNNER_TEMP/art-profile"
package=com.drivebench.controller
trap 'echo "::error title=Baseline Profile fixture::Line ${LINENO} failed on the test emulator"' ERR
[[ $(adb get-serialno) == emulator-* || $(adb shell getprop ro.boot.qemu | tr -d '\r') == 1 ]]
adb install -g "$RUNNER_TEMP/art-profile-local.apk" > "$out/install.txt"
adb shell pm art dump "$package" > "$out/before-launch.txt"
adb shell wm dismiss-keyguard
adb shell am start -W "$package/com.drivebench.controller.MainActivity" > "$out/first-launch.txt"
sleep 9
pid=$(adb shell pidof "$package" | tr -d '\r')
test -n "$pid"
adb logcat -d --pid="$pid" -s ProfileInstaller > "$out/profile-installer.txt"
adb shell pm art dump "$package" > "$out/after-first-launch.txt"
adb shell pm dump-profiles --dump-classes-and-methods "$package" > "$out/first-launch-profile-command.txt" || true
adb shell cat "/data/misc/profman/$package-primary.prof.txt" > "$out/first-launch-profile.txt" || true
# This shell command is a controlled check of profile availability, not a normal install step.
adb shell cmd package compile -f -m speed-profile "$package" > "$out/command.txt"
adb shell pm art dump "$package" > "$out/after-compile.txt"
for name in before-launch after-first-launch after-compile; do
  status=$(grep 'status=' "$out/$name.txt" | tr -d '\r' | tr '\n' ' ')
  printf '::notice title=Baseline Profile %s::%s\n' "$name" "$status"
done
source_count=$(wc -l < "$out/source-rules.txt")
profile_count=$(grep -c -E '^[HSP]*Lcom/drivebench/controller/.*;->' "$out/first-launch-profile.txt" || true)
printf '::notice title=Baseline Profile method coverage::source_rules=%s on-device_drivebench_methods_after_launch=%s\n' "$source_count" "$profile_count"
{
  printf '## Disposable Baseline Profile APK\n\n```text\n'
  cat "$out/assets.txt" "$out/first-launch.txt" "$out/profile-installer.txt" "$out/command.txt"
  printf '```\n'
} | tee -a "$GITHUB_STEP_SUMMARY"
