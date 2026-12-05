#!/usr/bin/env bash
set -euo pipefail

package=com.drivebench.controller.preview
tools="$RUNNER_TEMP/art-tools"
output="$RUNNER_TEMP/android-art-exact"
mkdir -p "$output"
trap 'echo "::error title=Exact ART fixture::Line ${LINENO} failed after emulator boot"' ERR
# Verify an emulator transport before manipulating an installation.
serial=$(adb get-serialno)
printf '%s\n' "$serial" > "$output/adb-serial.txt"
[[ $serial == emulator-* || $(adb shell getprop ro.boot.qemu | tr -d '\r') == 1 ]]
processor=$(find "$tools" -name trace_processor_shell -type f -print -quit)
test -f "$processor"
chmod u+x "$processor"

adb shell getprop | grep -E 'ro\.(build\.(fingerprint|version\.sdk|type)|product\.cpu\.abi)' > "$output/runtime.txt"
adb shell pm list packages --apex-only --show-versioncode | grep -i 'art' >> "$output/runtime.txt" || true
adb shell atrace --list_categories > "$output/categories.txt"
adb shell wm size 1080x1920
adb shell wm dismiss-keyguard

for mode in default speed; do
  trial="$output/$mode"
  mkdir "$trial"
  if adb shell pm path "$package" | grep -q '^package:'; then adb uninstall "$package" > /dev/null; fi
  adb install -g "$tools/reference.apk" > "$trial/install.txt"
  if [[ $mode == speed ]]; then
    start=$SECONDS
    adb shell cmd package compile -f -m speed "$package" > "$trial/compile.txt"
    grep -qi 'success' "$trial/compile.txt"
    printf 'compile_seconds=%s\n' "$((SECONDS-start))" >> "$trial/compile.txt"
  fi
  adb shell pm art dump "$package" > "$trial/compiler-state.txt"
  adb shell am force-stop "$package"

  remote="/data/misc/perfetto-traces/drivebench-$mode.pftrace"
  adb shell perfetto --txt -c - -o "$remote" < tools/latency/android-art/runtime.pbtxt > "$trial/perfetto.txt" 2>&1 &
  trace=$!
  sleep 3
  adb shell am start -W "$package/com.drivebench.controller.MainActivity" > "$trial/startup.txt"
  adb shell input tap 600 300
  sleep 2
  # UI-only exercise of the exact APK in Offline Practice. Authenticated tests run separately.
  adb shell 'for i in $(seq 1 12); do input touchscreen swipe 330 460 510 480 850; input touchscreen swipe 1480 570 1480 400 850; done'
  pid=$(adb shell pidof "$package" | tr -d '\r')
  test -n "$pid"
  wait "$trace"
  adb pull "$remote" "$trial/trace.pftrace" > /dev/null
  adb shell rm "$remote"
  adb shell dumpsys meminfo "$pid" > "$trial/meminfo.txt"
  adb shell cat "/proc/$pid/status" | grep -E '^(Name|Threads|VmRSS):' > "$trial/process.txt" || true
  adb logcat -d --pid="$pid" -v threadtime > "$trial/logcat.txt"

  "$processor" query --quiet --format csv "$trial/trace.pftrace" "
    SELECT s.name, count(*) AS events, max(s.dur)/1e6 AS max_ms,
      max(t.name) AS example_thread
    FROM slice s JOIN thread_track tr ON tr.id=s.track_id
      JOIN thread t ON t.utid=tr.utid JOIN process p ON p.upid=t.upid
    WHERE p.name='$package' AND (lower(s.name) LIKE '%jit%' OR lower(s.name) LIKE '%gc%'
       OR lower(s.name) LIKE '%suspend%' OR lower(s.name) LIKE '%compile%'
       OR lower(s.name) LIKE '%osr%')
    GROUP BY s.name ORDER BY events DESC;" > "$trial/runtime-slices.csv"
  adb shell pm art dump "$package" > "$trial/compiler-state-after.txt"
  {
    printf '\n## Published APK, %s\n\n```text\n' "$mode"
    cat "$trial/startup.txt" "$trial/compiler-state.txt" "$trial/runtime-slices.csv"
    printf '```\n'
  } | tee -a "$GITHUB_STEP_SUMMARY"
  evidence=$(tr -d '\r' < "$trial/runtime-slices.csv" | head -30)
  evidence=${evidence//'%'/'%25'}
  evidence=${evidence//$'\n'/'%0A'}
  printf '::notice title=ART exact APK %s::%s\n' "$mode" "$evidence"
done
