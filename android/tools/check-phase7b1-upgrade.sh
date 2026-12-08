#!/usr/bin/env bash
set -euo pipefail
package=com.drivebench.controller.preview
baseline="$RUNNER_TEMP/phase7b1-reference.apk"
candidate="$RUNNER_TEMP/phase7b1/DriveBench-Android-0.3.63-input-diagnostics.apk"
restore="$RUNNER_TEMP/phase7b1/DriveBench-Android-0.3.62-usb-restore.apk"
marker="/data/user/0/$package/files/phase7b1-upgrade-marker"

adb root
adb wait-for-device
test "$(adb shell id -u | tr -d '\r')" = 0
adb install "$baseline"
adb shell "mkdir -p '${marker%/*}' && echo retained > '$marker'"
uid_before="$(adb shell cmd package list packages -U "$package" | tr -d '\r')"
test -n "$uid_before"

check_update() {
  local apk="$1" code="$2" version="$3"
  adb install -r "$apk"
  local info launch
  info="$(adb shell dumpsys package "$package")"
  grep -Fq "versionCode=$code " <<< "$info"
  grep -Fq "versionName=$version" <<< "$info"
  test "$(adb shell cat "$marker" | tr -d '\r')" = retained
  test "$(adb shell cmd package list packages -U "$package" | tr -d '\r')" = "$uid_before"
  launch="$(adb shell am start -W -n "$package/com.drivebench.controller.MainActivity")"
  grep -Fq 'Status: ok' <<< "$launch"
  adb shell am force-stop "$package"
  printf '::notice title=In-place APK verification::%s (%s) launched with the original package UID and private file\n' "$version" "$code"
}

check_update "$candidate" 68 0.3.63-input-diagnostics
check_update "$restore" 69 0.3.62-usb-restore
