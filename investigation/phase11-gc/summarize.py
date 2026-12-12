"""Summarize bounded GC evidence without assuming co-occurrence is causation."""
import csv
import importlib.util
import json
from pathlib import Path
import sys
from collections import Counter

root = Path(sys.argv[1])
spec = importlib.util.spec_from_file_location("pipeline", sys.argv[2])
pipeline = importlib.util.module_from_spec(spec)
spec.loader.exec_module(pipeline)

def read(name):
    return (root / name).read_text(encoding="utf-8-sig")

frequency, start, stop = map(int, read("window.txt").strip().split(","))
coverage = json.loads(read("coverage.json"))
assert frequency == coverage["frequency"] and coverage["first"] <= start < stop <= coverage["last"] and coverage["lost"] == 0, coverage
replay = pipeline.leg(root)
ticks_us = lambda ticks: ticks * 1_000_000 // frequency
starts = {}
pause = {}
records = []
pauses = []
counts = Counter()
allocations = Counter()
trace = [json.loads(line) for line in read("gc-events.jsonl").splitlines()]
for event in trace:
    kind, role, tick = (event[key] for key in ("kind", "role", "tick"))
    active = start <= tick < stop
    fields = event.get("fields", {})
    if kind == "start":
        starts[role, fields.get("Count")] = event
        counts[role, "active" if active else "outside", fields.get("Depth")] += 1
    elif kind == "stop":
        started = starts.pop((role, fields.get("Count")), None)
        if started:
            records.append(dict(role=role, start_us=ticks_us(started["tick"] - start),
                                stop_us=ticks_us(tick - start), duration_us=ticks_us(tick - started["tick"]),
                                depth=fields.get("Depth"), number=fields.get("Count"),
                                reason=started["fields"].get("Reason"), type=started["fields"].get("Type")))
    elif kind == "suspend-start":
        pause[role] = {"start": tick, "reason": fields.get("Reason")}
    elif kind in ("suspend-complete", "restart-start") and role in pause:
        pause[role][kind] = tick
    elif kind == "restart-complete" and role in pause:
        data = pause.pop(role)
        entry = dict(role=role, reason=data["reason"], start_us=ticks_us(data["start"] - start),
                     restart_us=ticks_us(tick - start), suspend_envelope_us=ticks_us(tick - data["start"]))
        if "suspend-complete" in data and "restart-start" in data:
            entry["fully_suspended_us"] = ticks_us(data["restart-start"] - data["suspend-complete"])
        pauses.append(entry)
    elif kind == "allocation-tick" and active:
        frames = event.get("frames", [])
        site = next((frame for frame in frames if "DriveBench." in frame), "(unresolved application frame)")
        allocations[role, event.get("TypeName"), site] += 1

gen2 = [gc for gc in records if gc["depth"] == "2"]
# Keep full heap accounting and event ordering for each Gen 2 in the artifact.
gen2_details = []
for gc in gen2:
    joined = [p for p in pauses if p["role"] == gc["role"] and p["start_us"] <= gc["stop_us"] + 2000
              and p["restart_us"] >= gc["start_us"] - 2000]
    nearby = [e for e in trace if e["role"] == gc["role"] and e["kind"] in
              ("heap-stats", "per-heap-history", "global-history") and
              gc["start_us"] - 2000 <= ticks_us(e["tick"] - start) <= gc["stop_us"] + 5000]
    gen2_details.append(dict(gc=gc, nearby_pauses=joined, heap_events=nearby))

with (root / "resources.csv").open(encoding="utf-8-sig", newline="") as stream:
    resource_rows = list(csv.DictReader(stream))
selected_windows = {k: replay["windows"][k] for k in
                    ("ipc", "host_selection", "fresh_controller_interval", "feedback_send_interval")}
data = dict(coverage=coverage, active_hz=replay["armed_send_hz"], receiver=replay["receiver_summary"],
            peer=replay["peer_summary"], policy=read("gc-policy.txt").strip(),
            counts=[[*k, v] for k, v in sorted(counts.items()) if k[2] is not None],
            collections=records, suspensions=pauses, gen2=gen2_details,
            allocation_ticks=[[*k, v] for k, v in allocations.most_common(12)],
            resources=resource_rows, windows=selected_windows, diagnostics_tails=replay["tails"])
(root / "analysis.json").write_text(json.dumps(data, indent=2))
notice = lambda title, value: print(f"::notice title={title}::" + json.dumps(value, separators=(",", ":")))
notice("GC workload and metrics", {k: data[k] for k in ("coverage", "active_hz", "receiver", "peer", "policy", "counts", "windows")})
notice("GC time brackets", dict(collections=records, suspensions=pauses))
notice("Managed heap and native process samples", resource_rows[::5] + resource_rows[-1:])
notice("GC allocation sample sites", data["allocation_ticks"])
for g in gen2_details:
    notice("Gen 2 accounting", dict(gc=g["gc"], nearby_pauses=g["nearby_pauses"],
             heap=[{k: e[k] for k in ("kind", "fields", "extra")} for e in g["heap_events"]]))
assert "overflow=0" in replay["ingress"] and replay["armed_send_hz"] > 105 and "recoveries=0" in replay["peer_summary"]
