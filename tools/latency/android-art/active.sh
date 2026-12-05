#!/usr/bin/env bash
set -euo pipefail

mode=$1
seconds=$2
stages=$3
name=$4
input=${5:-touch}
train=${6:-false}
runtime_trace=${7:-on}
case $input in
  touch|gyro|gyro-offline|lifecycle|sender-component|gyro-component|transport|sender-launch|transport-launch|profile-touch|profile-gyro) ;;
  *) exit 2 ;;
esac
[[ $train == true || $train == false ]]
[[ $runtime_trace == on || $runtime_trace == off || $runtime_trace == wide || $runtime_trace == sched ]]
component=false
if [[ $input == *-component || $input == sender-launch || $input == gyro-offline ]]; then component=true; fi
standalone=false
if [[ $input == *-launch ]]; then standalone=true; fi
package=com.drivebench.controller.preview
runner="$package.test/com.drivebench.controller.ArtRuntimeTrial"
output="$RUNNER_TEMP/android-art-active/$name"
tools="$RUNNER_TEMP/art-tools"
mkdir -p "$output"
trap 'echo "::error title=Active ART fixture::Line ${LINENO} failed in $name"' ERR
[[ $(adb get-serialno) == emulator-* || $(adb shell getprop ro.boot.qemu | tr -d '\r') == 1 ]]
processor=$(find "$tools" -name trace_processor_shell -type f -print -quit)
test -f "$processor"
chmod u+x "$processor"

if [[ $input == lifecycle ]]; then
  # The lifecycle device verifies real Activity events, not renderer performance.
  adb shell wm size 720x1280
else
  adb shell wm size 1080x1920
fi
adb shell input keyevent KEYCODE_WAKEUP
adb shell wm dismiss-keyguard
adb shell input keyevent KEYCODE_MENU
# A fresh emulator otherwise displays Android's first-use immersive tutorial over the cockpit.
# Leave DriveBench's real focus and input-eligibility checks in effect during the trial.
adb shell settings put secure immersive_mode_confirmations confirmed
adb shell svc wifi enable
adb shell cmd wifi status > "$output/wifi.txt"
adb shell getprop | grep -E 'ro\.(build\.(fingerprint|version\.sdk|type)|product\.cpu\.abi)' > "$output/runtime.txt"
adb shell pm list packages --apex-only --show-versioncode | grep -i art >> "$output/runtime.txt" || true
adb install -g -r android/app/build/outputs/apk/debug/app-debug.apk > "$output/install.txt"
adb install -g -r android/app/build/outputs/apk/androidTest/debug/app-debug-androidTest.apk >> "$output/install.txt"
if [[ $mode == profile || $mode == speed-profile ]]; then
  unzip -Z1 android/app/build/outputs/apk/debug/app-debug.apk > "$output/apk-files.txt"
  grep -Fxq 'assets/dexopt/baseline.prof' "$output/apk-files.txt"
  grep -Fxq 'assets/dexopt/baseline.profm' "$output/apk-files.txt"
  adb shell pm art dump "$package" > "$output/profile-fresh-install.txt"
  cp android/app/src/main/baseline-prof.txt "$output/profile-rules.txt"
  if [[ $mode == speed-profile ]]; then
    adb shell am broadcast -a androidx.profileinstaller.action.INSTALL_PROFILE \
      -n "$package/androidx.profileinstaller.ProfileInstallReceiver" > "$output/profile-install-command.txt"
    adb shell am force-stop "$package"
  fi
fi
if [[ $mode == speed || $mode == speed-profile ]]; then
  start=$SECONDS
  adb shell cmd package compile -f -m "$mode" "$package" > "$output/compile.txt"
  grep -qi 'success' "$output/compile.txt"
  printf 'compile_seconds=%s\n' "$((SECONDS-start))" >> "$output/compile.txt"
fi
adb shell pm art dump "$package" > "$output/compiler-state.txt"
if [[ $mode == speed || $mode == speed-profile ]] && ! grep -Fq "[status=$mode]" "$output/compiler-state.txt"; then
  echo "::error title=ART compiler filter::The package compile command succeeded without applying $mode."
  exit 1
fi
adb shell am force-stop "$package"
if [[ $input == gyro || $input == gyro-offline ]]; then adb emu sensor status > "$output/emulator-sensors.txt"; fi

invite=""
credentials=""
peer=""
load_pid=""
load_session=""
cleanup() {
  if [[ -n $load_pid ]]; then adb shell kill "$load_pid" >/dev/null 2>&1 || true; fi
  if [[ -n $load_session ]]; then wait "$load_session" 2>/dev/null || true; fi
  if [[ -n $peer ]]; then kill "$peer" 2>/dev/null || true; fi
  if [[ -n $credentials ]]; then rm -r "$credentials"; fi
}
trap cleanup EXIT
if [[ $component == false ]]; then
  # The pairing invitation is ephemeral and stays outside logs and artifacts.
  credentials=$(mktemp -d "$RUNNER_TEMP/art-peer.XXXXXX")
  peerMode=--android-art-peer
  if [[ $input == lifecycle ]]; then peerMode=--android-art-lifecycle-peer; fi
  DRIVEBENCH_FEEDBACK_MODE=dedicated dotnet tests/DriveBench.NetworkTests/bin/Release/net10.0/DriveBench.NetworkTests.dll \
    "$peerMode" "$credentials/invite" "$credentials/finish" > "$output/peer.txt" 2>&1 &
  peer=$!
  for ((i=0; i<100; i++)); do
    [[ -s $credentials/invite ]] && break
    sleep .1
  done
  test -s "$credentials/invite"
  invite=$(cat "$credentials/invite")
  [[ $invite =~ ^drivebench://pair\?v=1\&host=10\.0\.2\.2\&port=[0-9]+\&pin=[a-fA-F0-9]+\&token=[a-zA-Z0-9_-]+$ ]]
  # Wait for the disposable guest's Wi-Fi interface to acquire IPv4 before any pairing attempt.
  # A failure here describes the test environment and never consumes the invitation.
  wifi_address=false
  for ((i=0; i<20; i++)); do
    adb shell ip -4 addr show wlan0 > "$output/wifi-address.txt" 2>&1 || true
    if grep -Eq '[[:space:]]inet[[:space:]]+[0-9]' "$output/wifi-address.txt"; then wifi_address=true; break; fi
    sleep .5
  done
  if [[ $wifi_address != true ]]; then
    printf '::error title=Android emulator network::The Wi-Fi interface did not acquire IPv4 before pairing.\n'
    exit 1
  fi
fi
if [[ ${ART_SCOPE:-} == phase6-contended ]]; then
  # One normal-priority CPU consumer on the disposable two-core guest, with no affinity changes.
  adb shell 'echo $$; exec /system/bin/toybox yes >/dev/null' > "$output/guest-load.txt" 2>&1 &
  load_session=$!
  for ((i=0; i<30; i++)); do
    load_pid=$(head -1 "$output/guest-load.txt" | tr -d '\r')
    [[ $load_pid =~ ^[0-9]+$ ]] && break
    sleep .1
  done
  [[ $load_pid =~ ^[0-9]+$ ]]
  adb shell "kill -0 $load_pid"
fi
if [[ $input == lifecycle ]]; then
  instrument_status=0
  adb shell "am instrument -w -r -e pairing '$invite' -e input lifecycle -e network_fixture emulator '$runner'" > "$output/instrumentation.txt" || instrument_status=$?
  result=$(grep -E '(PASS|FAIL) DriveBench runtime connection lifecycle' "$output/instrumentation.txt" || true)
  if [[ -z $result ]]; then
    adb logcat -d -t 150 -v brief -s AndroidRuntime > "$output/activity-errors.txt" || true
    detail=$(grep -E 'INSTRUMENTATION_(FAILED|ABORTED|RESULT)|^Error' "$output/instrumentation.txt" | head -6 || true)
    crash=$(grep -E 'AndroidRuntime.*(FATAL EXCEPTION|Exception:|at com.drivebench.controller)' "$output/activity-errors.txt" | grep -v 'drivebench://' | tail -15 || true)
    detail="exit=$instrument_status"$'\n'"$detail"$'\n'"$crash"
    detail=${detail//%/%25}
    detail=${detail//$'\n'/%0A}
    printf '::error title=Android lifecycle process::%s\n' "$detail"
    exit 1
  fi
  printf '::notice title=Android lifecycle::%s\n' "$result"
  while IFS= read -r receipt; do
    printf '::notice title=Android lifecycle boundary::%s\n' "$receipt"
  done < <(grep '^lifecycle ' "$output/instrumentation.txt" || true)
  touch "$credentials/finish"
  if ! wait "$peer"; then cat "$output/peer.txt"; exit 1; fi
  cat "$output/peer.txt"
  [[ $result == 'PASS DriveBench runtime connection lifecycle' ]]
  exit 0
fi
if [[ $input == profile-* ]]; then
  cockpit=${input#profile-}
  adb shell "am start -W -n '$package/com.drivebench.controller.ArtLabActivity' --ei seconds '$seconds' --es pairing '$invite' --es cockpit '$cockpit'" > "$output/normal-launch.txt"
  pid=$(adb shell pidof "$package" | tr -d '\r')
  [[ $pid =~ ^[0-9]+$ ]]
  for ((i=0; i<28; i++)); do
    adb logcat -d --pid="$pid" -v raw -s DriveBenchArtTrial > "$output/normal-logcat.txt"
    grep -Eq 'Cockpit profile armed|FAIL Android ART' "$output/normal-logcat.txt" && break
    sleep 1
  done
  if ! grep -q 'Cockpit profile armed' "$output/normal-logcat.txt"; then
    cat "$output/normal-logcat.txt"
    exit 1
  fi
  # The emulator cockpit is landscape at 1920x1080. Send a gesture to the steering or pedal half.
  if [[ $cockpit == gyro ]]; then coordinates='1450 720 1450 500'; else coordinates='470 620 720 620'; fi
  adb shell "end=\$((\$(date +%s) + $seconds)); while [ \$(date +%s) -lt \$end ]; do input touchscreen swipe $coordinates 900; done" > "$output/gestures.txt"
  for ((i=0; i<5; i++)); do
    adb logcat -d --pid="$pid" -v raw -s DriveBenchArtTrial > "$output/normal-logcat.txt"
    grep -Eq 'PASS authenticated Android ART cockpit profile|FAIL Android ART' "$output/normal-logcat.txt" && break
    sleep 1
  done
  cat "$output/normal-logcat.txt"
  grep -Fxq 'PASS authenticated Android ART cockpit profile' "$output/normal-logcat.txt"
  touch "$credentials/finish"
  if ! wait "$peer"; then cat "$output/peer.txt"; exit 1; fi
  cat "$output/peer.txt"
  adb shell am broadcast -a androidx.profileinstaller.action.SAVE_PROFILE \
    -n "$package/androidx.profileinstaller.ProfileInstallReceiver" > "$output/profile-save.txt"
  sleep 2
  adb shell pm dump-profiles --dump-classes-and-methods "$package" > "$output/profile-dump.txt"
  adb shell "grep -E '^[HSP]*Lcom/drivebench/controller/' '/data/misc/profman/$package-primary.prof.txt'" > "$output/runtime-profile.txt"
  regex='(UdpPacingKt|PhoneLink|LanWire|MainActivity|ControllerView|GyroSteering|SessionCoordinator);->'
  printf '::notice title=ART normal cockpit profile::mode=%s rules=%s targeted methods=%s\n' "$cockpit" \
    "$(wc -l < "$output/runtime-profile.txt")" "$(grep -Ec "$regex" "$output/runtime-profile.txt")"
  grep -E "$regex" "$output/runtime-profile.txt" > "$output/cockpit-methods.txt"
  exit 0
fi

remote="/data/misc/perfetto-traces/drivebench-active.pftrace"
if [[ $runtime_trace != off ]]; then
  allowance=15
  if [[ $component == false ]]; then allowance=30; fi
  buffer_kb=8192
  if [[ $runtime_trace == wide ]]; then buffer_kb=131072; fi
  if [[ $runtime_trace == sched ]]; then buffer_kb=262144; fi
  sed -e "s/size_kb: 8192/size_kb: $buffer_kb/" -e "s/duration_ms: 55000/duration_ms: $(((seconds+allowance)*1000))/" \
      tools/latency/android-art/runtime.pbtxt \
      > "$output/perfetto.pbtxt"
  if [[ $runtime_trace == sched ]]; then
    sed -i '/atrace_categories: "am"/d; /ftrace_config {/a\      ftrace_events: "sched/sched_switch"\n      ftrace_events: "sched/sched_waking"\n      drain_period_ms: 100\n      buffer_size_kb: 4096' "$output/perfetto.pbtxt"
  fi
  adb shell "echo \$\$; exec perfetto --txt -c - -o '$remote'" < "$output/perfetto.pbtxt" > "$output/perfetto.txt" 2>&1 &
  trace=$!
  sleep 2
fi
if [[ $standalone == true ]]; then
  extra=""
  if [[ $component == false ]]; then extra="--es pairing '$invite'"; fi
  adb shell "am start -W -n '$package/com.drivebench.controller.ArtLabActivity' --ei seconds '$seconds' $extra" > "$output/normal-launch.txt"
  normal_pid=$(adb shell pidof "$package" | tr -d '\r')
  [[ $normal_pid =~ ^[0-9]+$ ]]
  if [[ $runtime_trace != off ]]; then wait "$trace"; else sleep "$seconds"; fi
  if [[ -n $load_pid ]]; then
    adb shell "kill -0 $load_pid && kill $load_pid"
    wait "$load_session" || true
    load_pid=""
    load_session=""
  fi
  for ((i=0; i<15; i++)); do
    adb logcat -d --pid="$normal_pid" -v raw -s DriveBenchArtTrial > "$output/normal-logcat.txt"
    grep -Eq '(PASS|FAIL) .*Android ART' "$output/normal-logcat.txt" && break
    sleep 1
  done
  sed 's/^art_chunk=/INSTRUMENTATION_STATUS: art_chunk=/' "$output/normal-logcat.txt" > "$output/instrumentation.txt"
  adb logcat -d --pid="$normal_pid" -v threadtime | grep -Ei 'classloadercontext|dex2oat|odex|oat file' > "$output/classloader.txt" || true
  adb shell dumpsys meminfo "$normal_pid" > "$output/memory.txt"
  if [[ $train == true ]]; then
    adb shell am broadcast -a androidx.profileinstaller.action.SAVE_PROFILE \
      -n "$package/androidx.profileinstaller.ProfileInstallReceiver" > "$output/runtime-profile.txt" || true
    sleep 2
    adb shell pm dump-profiles --dump-classes-and-methods "$package" >> "$output/runtime-profile.txt" || true
    adb shell "grep -E '^[HSP]*Lcom/drivebench/controller/' '/data/misc/profman/$package-primary.prof.txt' | head -600" \
      >> "$output/runtime-profile.txt" || true
  fi
else
  adb shell "am instrument -w -r -e pairing '$invite' -e seconds '$seconds' -e stages '$stages' -e input '$input' -e train_profile '$train' '$runner'" > "$output/instrumentation.txt"
fi
result=passed
if ! grep -Eq 'PASS (authenticated Android ART|Android ART component) trial' "$output/instrumentation.txt"; then
  result=failed
  detail=$(grep 'FAIL Android ART trial' "$output/instrumentation.txt" | head -1 || true)
  printf '::error title=Authenticated trial failed::%s\n' "${detail:-instrumentation terminated before verifying the session}"
  adb logcat -d -t 320 -s ActivityManager ActivityTaskManager AndroidRuntime > "$output/activity-errors.txt" || true
  windows=$(adb shell dumpsys window displays | grep -E 'mCurrentFocus|mFocusedApp' | tr -d '\r' | head -4 || true)
  printf '%s\n' "$windows" > "$output/activity-focus.txt"
  windows=${windows//$'\n'/'%0A'}
  printf '::notice title=Test emulator window focus::%s\n' "$windows"
  grep -q '^INSTRUMENTATION_STATUS: art_chunk=trial.txt:' "$output/instrumentation.txt" || exit 1
  if [[ $runtime_trace != off ]]; then
    trace_pid=$(head -1 "$output/perfetto.txt" | tr -d '\r')
    if [[ $trace_pid =~ ^[0-9]+$ ]]; then adb shell kill -INT "$trace_pid" || true; fi
  fi
fi
if [[ $component == false ]]; then
  touch "$credentials/finish"
  if ! wait "$peer"; then result=failed; fi
fi
python3 - "$output" "$stages" "$component" "$train" "$result" "$standalone" <<'PY'
from base64 import b64decode
from pathlib import Path
import sys

directory = Path(sys.argv[1])
required = {"trial.txt"} if sys.argv[3] == "true" else {"compact.csv", "trial.txt"}
if sys.argv[2] == "on":
    required.add("stages.csv")
optional = {"runtime-profile.txt"} if sys.argv[4] == "true" and sys.argv[6] == "false" else set()
if sys.argv[5] == "passed":
    required |= optional
seen = set()
prefix = "INSTRUMENTATION_STATUS: art_chunk="
for line in (directory / "instrumentation.txt").read_text().splitlines():
    if line.startswith(prefix):
        name, body = line.removeprefix(prefix).split(":", 1)
        if name not in required | optional:
            raise ValueError(f"Unexpected trial output {name}")
        with (directory / name).open("ab" if name in seen else "wb") as out:
            out.write(b64decode(body, validate=True))
        seen.add(name)
if not required <= seen:
    raise ValueError(f"Missing instrumented capture {required-seen}")
PY
adb shell pm art dump "$package" > "$output/compiler-state-after.txt"
if [[ $mode == profile ]]; then
  adb shell pm dump-profiles --dump-classes-and-methods "$package" > "$output/profile-dump-command.txt" || true
  adb shell "grep -E '^[HSP]*Lcom/drivebench/controller/' '/data/misc/profman/$package-primary.prof.txt' | head -1200" \
    > "$output/profile-after-launch.txt" || true
  printf '::notice title=Phase 6 ordinary-profile install::%s; observed stored application rules=%s\n' \
    "$(grep 'status=' "$output/compiler-state-after.txt" | tr -d '\r')" "$(wc -l < "$output/profile-after-launch.txt")"
  adb shell am force-stop "$package"
  adb shell am start -W -n "$package/com.drivebench.controller.MainActivity" > "$output/profile-subsequent-launch.txt"
  adb shell pm art dump "$package" > "$output/profile-after-relaunch.txt"
fi
if [[ $runtime_trace != off ]]; then
  if [[ $standalone == false ]]; then wait "$trace"; fi
  adb pull "$remote" "$output/trace.pftrace" > /dev/null
  adb shell rm "$remote"
  pid=$(sed -n 's/^.* process=\([0-9]*\) start_boottime_us=.*/\1/p' "$output/trial.txt")
  [[ $pid =~ ^[0-9]+$ ]]

  "$processor" query --quiet --format csv "$output/trace.pftrace" "
    SELECT s.name, t.tid, t.name AS thread, p.pid, s.ts, s.dur
    FROM slice s JOIN thread_track tr ON tr.id=s.track_id
      JOIN thread t ON t.utid=tr.utid JOIN process p ON p.upid=t.upid
    WHERE p.pid=$pid AND s.dur>=0 AND (lower(s.name) LIKE '%jit%'
        OR lower(s.name) LIKE '%gc%' OR lower(s.name) LIKE '%suspend%'
        OR lower(s.name) LIKE '%compile%' OR lower(s.name) LIKE '%osr%')
    ORDER BY s.ts;" > "$output/runtime-slices.csv"
  "$processor" query --quiet --format csv "$output/trace.pftrace" "
    SELECT name, idx, value FROM stats WHERE value>0 AND
      (severity IN ('error','data_loss') OR name LIKE '%overwrit%');
  " > "$output/trace-loss.csv"
  "$processor" query --quiet --format csv "$output/trace.pftrace" "
    SELECT clock_id, clock_name, min(ts) AS first_ts, max(ts) AS last_ts
    FROM clock_snapshot GROUP BY clock_id, clock_name;
  " > "$output/clocks.csv"
  "$processor" query --quiet --format csv "$output/trace.pftrace" 'SELECT start_ts, end_ts FROM trace_bounds;' > "$output/trace-bounds.csv"
  if [[ $runtime_trace == sched ]]; then
    sed "s/@APP_PID/$pid/g" tools/latency/android-art/cache-locks.sql > "$output/cache-lock-query.sql"
    "$processor" query --quiet --format csv -f "$output/cache-lock-query.sql" "$output/trace.pftrace" > "$output/jit-cache-locks.csv"
  fi
fi
python3 tools/latency/android-art/summarize.py "$output" > "$output/report.txt"
{
  printf '\n## %s\n\n```text\n' "$name"
  cat "$output/compiler-state.txt" "$output/report.txt"
  printf '```\n'
} | tee -a "$GITHUB_STEP_SUMMARY"
mapfile -t lines < "$output/report.txt"
for ((i=0;i<${#lines[@]};i+=10)); do
  evidence=$(printf '%s\n' "${lines[@]:i:10}")
  evidence=${evidence//'%'/'%25'}
  evidence=${evidence//$'\n'/'%0A'}
  printf '::notice title=Android ART %s %s::%s\n' "$name" "$i" "$evidence"
done
[[ $result == passed ]]
