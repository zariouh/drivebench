"""Summarize bounded Android ART experiment output without assuming exact histogram percentiles."""
import csv
import math
import re
import sys
from collections import Counter
from pathlib import Path

root = Path(sys.argv[1])


def lines(name):
    return list(csv.reader((root / name).open(newline="", encoding="utf-8")))


def buckets(rows, header):
    bounds = [0] + rows[header][1:-1] + ["inf"]
    for row in rows:
        if row[0] != "metric":
            continue
        name, maximum = row[1:3]
        detailed = len(row) == len(bounds) + 5
        counts = list(map(int, row[6:] if detailed else row[3:]))
        if sum(counts) == 0:
            continue
        candidates = [f"{lo}..{hi}" for lo, hi in zip(bounds, bounds[1:])]
        percentiles = []
        for fraction in (.5, .95, .99):
            goal = math.ceil(sum(counts) * fraction)
            for i, count in enumerate(counts):
                goal -= count
                if goal <= 0:
                    percentiles.append(candidates[i])
                    break
        total = sum(counts)
        tail = f" over_threshold={row[4]} overwritten={row[5]}" if detailed else ""
        if name in ("sender-armed-gap", "COMPONENT_SLOT_GAP", "SENSOR_SAMPLE_GAP", "feedback-gap"):
            thresholds = (75_000, 100_000) if name == "feedback-gap" else (20_000, 30_000, 50_000, 100_000)
            for threshold in thresholds:
                if str(threshold) not in bounds:
                    continue
                exceptional = sum(counts[bounds.index(str(threshold)):])
                tail += f" ge_{threshold}_us={exceptional} ({1_000 * exceptional / total:.3f}/1000)"
        print(f"{name} n={total} p50/p95/p99_us={'/'.join(percentiles)} max_us={maximum}{tail}")


trial = (root / "trial.txt").read_text()
for line in trial.splitlines():
    if re.match(r"(source|launch_to|process_cpu|session_end|art\.gc\.)", line):
        print(line)

if (root / "runtime-profile.txt").is_file():
    profile = (root / "runtime-profile.txt").read_text().splitlines()
    rules = [line for line in profile if re.match(r"[HSP]*Lcom/drivebench/controller/", line)]
    saved = any("Profile saved to" in line for line in profile)
    print(f"runtime_profile_dump_saved={saved} selected_rules={len(rules)} method_rules={sum('->' in rule for rule in rules)}")
    for method in ("UdpPacingKt", "PhoneLink", "LanWire", "MainActivity", "ControllerView", "GyroSteering", "SessionCoordinator"):
        print(f"runtime_profile_{method}={sum('/' + method in rule and '->' in rule for rule in rules)} method_rules")

for path in ("compiler-state.txt", "compile.txt"):
    if (root / path).is_file():
        for line in (root / path).read_text().splitlines():
            if "status=" in line or line.startswith("compile_seconds="):
                print(line.strip())

if (root / "normal-launch.txt").is_file():
    for line in (root / "normal-launch.txt").read_text().splitlines():
        if line.startswith(("LaunchState:", "TotalTime:", "WaitTime:")):
            print(line)
    for line in (root / "memory.txt").read_text().splitlines():
        if any(marker in line for marker in (".oat mmap", "TOTAL PSS:", "TOTAL RSS:")):
            print(line.strip())

if (root / "compact.csv").is_file():
    compact = lines("compact.csv")
    buckets(compact, next(i for i, row in enumerate(compact) if row[0] == "histogram_upper_bounds_exclusive_us"))
    for row in compact:
        if row[0] == "coverage":
            print(",".join(row))
    sender = next((row for row in compact if row[:2] == ["coverage", "sender"]), None)
    if sender and int(sender[3]) > 0 and int(sender[6]) == 0:
        first, last = map(int, sender[10:12])
        width = 300_000_000
        counts = [0] * (1 + (last - first) // width)
        for row in compact:
            if row[:3] != ["outlier", "sender", "1"] or int(row[6]) < 50_000:
                continue
            timestamp = int(row[5])
            if first <= timestamp <= last:
                counts[(timestamp - first) // width] += 1
        print(f"sender_ge_50ms_5min_windows={counts} armed_span_us={last-first}")

stages = []
if (root / "stages.csv").is_file():
    stages = lines("stages.csv")
    buckets(stages, 1)

runtime_file = root / "runtime-slices.csv"
if runtime_file.is_file():
    with runtime_file.open(newline="") as stream:
        events = list(csv.DictReader(stream))
    with (root / "trace-loss.csv").open(newline="") as stream:
        loss = list(csv.DictReader(stream))
    clock = (root / "clocks.csv").read_text().lower()
    bounds_path = root / "trace-bounds.csv"
    trial_span = re.search(r"start_boottime_us=(\d+) end_boottime_us=(\d+)", trial)
    if bounds_path.is_file() and trial_span:
        _, bounds = lines(bounds_path.name)
        start, end = (int(t) * 1000 for t in trial_span.groups())
        low, high = map(int, bounds)
        print(f"trace_event_bounds_span_measurement={low <= start <= end <= high} "
              f"first_event_to_start_us={(start-low)//1000} end_to_last_event_us={(high-end)//1000}")
    kinds = Counter(
        "osr-labelled" if re.search(r"\bosr\b|on.stack.replacement", e["name"], re.I)
        else "jit-labelled" if "jit" in e["name"].lower()
        else "suspension-labelled" if "suspend" in e["name"].lower()
        else "gc-or-other" for e in events
    )
    print(f"runtime_slice_counts={dict(kinds)} trace_error_or_loss_rows={len(loss)} boottime_snapshot={'boottime' in clock}")
    app_compiles = [e for e in events if e["name"].startswith("JIT compiling ") and "com.drivebench.controller." in e["name"]]
    app_kinds = Counter((re.findall(r"\(kind=([^)]*)\)", e["name"]) or ["unlabelled"])[0] for e in app_compiles)
    suspension = [int(e["dur"]) / 1000 for e in events if "Mutator threads suspended" in e["name"]]
    print(f"app_method_compilations={dict(app_kinds)} longest_observed_mutator_suspension_us={max(suspension, default=None)}")
    for e in sorted(app_compiles, key=lambda event: int(event["dur"]), reverse=True)[:8]:
        print(f"app_compile tid={e['tid']} ts_ns={e['ts']} dur_ns={e['dur']} {e['name'].split(' from ', 1)[0]}")
    for event in [e for e in events if re.search(r"jit|osr|compile", e["name"], re.I)][:6]:
        print(f"runtime_example tid={event['tid']} thread={event['thread']} pid={event['pid']} ts_ns={event['ts']} dur_ns={event['dur']} {event['name']}")
    if "boottime" in clock:
        spans = []
        for row in stages:
            if row[0] != "outlier":
                continue
            stage, at, length, tid = row[1:]
            finish, begin = int(at)*1000, (int(at)-int(length))*1000
            candidates = [
                e for e in events
                if int(e["ts"]) + int(e["dur"]) > begin and int(e["ts"]) < finish
            ]
            for e in candidates:
                spans.append((stage, int(length), tid, e))
        print(f"trace_overlaps={len(spans)} same_tid={sum(tid == e['tid'] for _, _, tid, e in spans)}")
        if loss:
            print("trace_overlap_coverage=partial; matches use available slices and missing matches are inconclusive")
        for stage, length, tid, e in sorted(spans, key=lambda row: -row[1])[:6]:
            print(f"overlap stage={stage} elapsed_us={length} app_tid={tid} runtime_tid={e['tid']} {e['name']}")
        for label, matches in (
            ("same_thread", [span for span in spans if span[2] == span[3]["tid"]]),
            ("osr_compile", [span for span in spans if "(kind=osr)" in span[3]["name"].lower()]),
        ):
            for stage, length, tid, event in sorted(matches, key=lambda row: -row[1])[:12]:
                print(f"{label}_overlap stage={stage} elapsed_us={length} app_tid={tid} runtime_tid={event['tid']} "
                      f"runtime_ts_ns={event['ts']} runtime_dur_ns={event['dur']} {event['name'].split(' from ', 1)[0]}")

locks_file = root / "jit-cache-locks.csv"
if locks_file.is_file():
    with locks_file.open(newline="") as stream:
        locks = list(csv.DictReader(stream))
    print(f"jit_cache_lock_waits={len(locks)} ge_5ms={sum(float(r['wait_ms']) >= 5 for r in locks)}")
    for record in locks[:8]:
        print("jit_cache_wait " + " ".join(f"{key}={value}" for key, value in record.items()))
