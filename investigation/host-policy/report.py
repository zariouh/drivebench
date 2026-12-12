"""Summarize Host policy runs and retain the tier and sequence joins."""
from bisect import bisect_right
from collections import Counter, defaultdict
import csv
import json
from pathlib import Path
import sys

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "ipc-boundaries"))
from analyze import analyze, load, stages
from summarize import exact, leg as compact_leg

ROOT = Path(sys.argv[1])


def read(path):
    return path.read_text(encoding="utf-8-sig").strip()


def rows(path):
    with path.open(encoding="utf-8-sig", newline="") as source:
        return list(csv.DictReader(source))


def stats(data):
    # n, median, p95, p99, p99.9, max, count at or above stated threshold.
    if not data or not data["n"]:
        return []
    q = data.get("quantiles_us") or data["quantile_bins_us"]
    return [data["n"], *q.values(), data["maximum_us"], data["at_or_above"]]


def measure(path):
    stage_groups, coverage, _ = stages(path)
    writes, writer = stage_groups["write"][0]
    frequency, start, stop = map(int, read(path / "window.txt").split(","))
    first = writes[0]["selected"]
    frame = next((r for r in writes if r["frame"] == 10000), None)
    reference = frame["write_start"] if frame else 0
    ticks = [r["write_start"] for r in writes]
    to_us = lambda a, b: round((b-a)*1_000_000/frequency, 1)
    process = {r["role"]: int(r["pid"]) for r in rows(path / "processes.csv")}
    roles = {int(r["tid"]): r["role"] for r in rows(path / "critical-workers.csv")}
    pending = defaultdict(list)
    host_events = []
    background = set()
    settings = set()
    writer_events = []
    for r in rows(path / "worker-jit.csv"):
        pid, tid, t = (int(r[key]) for key in ("pid", "tid", "tick"))
        is_host = pid == process["host"]
        if not is_host and tid != writer["tid"]:
            continue
        if r["event"] == "background-start" and is_host:
            background.add(tid)
        if r["event"] == "settings" and is_host:
            settings.add(r["tier"])
        identity = (pid, tid, r["method_id"])
        if r["event"] == "start":
            pending[identity].append(t)
        if r["event"] == "load" and pending[identity]:
            begin = pending[identity].pop()
            current = bisect_right(ticks, begin)
            next_frame = writes[current]["frame"] if current < len(writes) else None
            data = dict(method=r["method"], tid=tid, tier=r["tier"], start=begin, end=t,
                        us=to_us(begin,t), next_frame=next_frame,
                        phase="before-arm" if begin < first else "active" if begin < writes[-1]["write_done"] else "retiring")
            (host_events if is_host else writer_events).append(data)
    for r in host_events:
        r["role"] = roles.get(r["tid"], "tiering-background" if r["tid"] in background else "other")
    counts = defaultdict(dict)
    for event in host_events:
        summary = counts[event["role"]].setdefault(event["phase"], {"n": 0, "us": 0, "tiers": Counter()})
        summary["n"] += 1
        summary["us"] += event["us"]
        summary["tiers"][event["tier"]] += 1
    cpu_ticks = Counter()
    previous = {}
    gc = Counter()
    for r in rows(path / "scheduler.csv"):
        t, tid, pid, detail = (int(r[k]) for k in ("tick","tid","pid","detail"))
        kind = r["kind"]
        if pid == process["host"] and start <= t <= stop and kind.startswith("gc-"):
            gc[kind if kind != "gc-start" else f"{kind}/{detail}"] += detail if kind == "gc-allocation-tick" else 1
        if kind == "in":
            previous[tid] = t
        if kind == "out" and tid in previous:
            cpu_ticks[tid] += max(0, min(t,stop) - max(previous.pop(tid),start))
    all_metrics = compact_leg(path)
    baseline = load(path/"startup.csv")[1][0]
    launch = int(read(path/"launch-tick.txt"))
    wanted = ("ipc", "host_selection", "host_read_process", "fresh_controller_interval", "feedback_send_interval",
              "feedback_deadline_lateness", "feedback_native_wait_overshoot", "udp_ingress_gap")
    window = [w for w in writes if start <= w["selected"] <= stop]
    writer_latency = exact((int(to_us(w["write_start"], w["write_done"])) for w in window), 1000)
    segments = {"whole": stats(writer_latency), "post10000": stats(exact(
        (int(to_us(w["write_start"],w["write_done"])) for w in window if w["frame"] > 10000), 1000))}
    dry = dict()
    if stage_groups["read"] and stage_groups["output"]:
        diagnostic = analyze(path, start_after=writes[min(len(writes)-1, 129)]["selected"])
        dry = {key: stats(value) for key,value in diagnostic["metrics"].items() if key in (
                "selection_to_read","reader_processing","movement_selection","submit","verify","encoding")}
    active_jit = sorted((e for e in host_events if e["phase"]=="active" and e["role"] in ("ipc-reader","controller-output")),
                        key=lambda e:e["us"], reverse=True)
    event_excerpt = lambda e: [e["role"], e["phase"], e["tier"], e["us"], e["next_frame"], e["method"]]
    reader_jits = [e for e in host_events if e["method"] == "DriveBench.Host.HostFrameReader.ReadDedicated"]
    result = {"startup_us": {k: to_us(launch, baseline[k]) for k in (
                  "entry","host_created","ipc_connected","controller_reported","owner_neutral")},
              "activation_us": to_us(start, first), "seconds": to_us(start,stop)/1e6,
              "armed_hz": all_metrics["armed_send_hz"], "ipc_frames": len(writes),
              "resources": all_metrics["receiver_summary"], "peer": all_metrics["peer_summary"],
              "contention": json.loads(read(path/"contention.json")),
              "thread_etw_ms": {role: round(cpu_ticks[tid]*1e3/frequency,2) for tid,role in roles.items()},
              "host_gc": gc, "prepared": stage_groups["prepare"][0][0],
              "ingress": all_metrics["ingress"].splitlines()[3:7], "writer_us": segments,
              "metrics": {k:stats(all_metrics["windows"].get(k)) for k in wanted}, "diagnostic_us": dry,
              "slot_probe": read(path/"slot-probe.txt"),
              "instrument": {"omitted":sum(l["omitted"] for l in coverage.values()),"lanes":coverage},
              "build": all_metrics["headers"], "hashes":json.loads(read(path/"host-binaries.json")),
              "config":json.loads(read(path/"host.runtimeconfig.json")),
              "runtime_flags":sorted(settings),"compilation":counts, "host_events":host_events,
              "writer_events":writer_events, "frame10000":frame,
              "jit_coverage":read(path/"jit-coverage.txt"),"kernel":read(path/"scheduler-coverage.txt")}
    summary = {k:result[k] for k in ("startup_us","activation_us","seconds","armed_hz","ipc_frames","resources","peer","contention",
               "thread_etw_ms","host_gc","writer_us","metrics","diagnostic_us","slot_probe")}
    summary["prepared_fix"] = int(result["prepared"][0]["enabled"])
    summary["omitted"] = result["instrument"]["omitted"]
    if frame:
        summary["at10000"] = [frame["net_seq"],to_us(frame["write_start"],frame["write_done"]),frame["pending_calls"]]
    if "overflow=0" not in all_metrics["ingress"]:
        summary["ingress"] = result["ingress"]
    warm = path / "host-warmup-enabled.txt"
    if warm.exists():
        summary["extra_host_warmup"] = read(warm)
    events = {"settings":result["runtime_flags"],"reader":[event_excerpt(e) for e in reader_jits],
              "critical_active":[event_excerpt(e) for e in active_jit[:5]],"inventory":counts,
              "jit":result["jit_coverage"],"kernel":result["kernel"]}
    if reader_jits and reference:
        events["reader_to_frame10000_us"] = [[to_us(reference,e["start"]),to_us(reference,e["end"])] for e in reader_jits]
    if warm.exists():
        target = ("LatencyTrace.NoteHostRead", "LatencyTrace+Sample..ctor",
                  "MovementAdmission.get_Sequence", "MovementAdmission..ctor")
        events["warmup_targets"] = [event_excerpt(e) for e in host_events
                                    if any(e["method"].endswith(t) for t in target) or
                                    e["method"].endswith("MovementWakeTimer.Arm")]
    return result, summary, events


output = {}
failures = []
for path in sorted(ROOT.glob("leg-*")):
    try:
        result, summary, events = measure(path)
        output[path.name] = result
        for title, value in (("metrics", summary), ("JIT", events)):
            print(f"::notice title={path.name} {title}::" + json.dumps(value,separators=(",",":")))
    except (AssertionError, OSError, KeyError, ValueError, IndexError) as e:
        failures.append(f"{path.name}: {type(e).__name__} {e}")
        print(f"::warning title={path.name} evidence::{e}")
(ROOT/"host-policy-report.json").write_text(json.dumps(output,indent=2))
if failures or not output:
    raise SystemExit(", ".join(failures) or "No policy legs")
