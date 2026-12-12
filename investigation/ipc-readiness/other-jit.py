"""Join additional cold JIT starts to recorded application brackets without rerunning playback."""
from bisect import bisect_left, bisect_right
import collections
import csv
import json
from pathlib import Path
import sys

from targets import TARGET

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "ipc-boundaries"))
from analyze import load, stages

STAGES = {
    "write": (("pre-encode", "selected", "encode_start"), ("encode", "encode_start", "encode_done"),
              ("pre-write", "encode_done", "write_start"), ("native-write", "write_start", "write_done")),
    "read": (("post-read", "read_done", "process_done"),),
    "output": (("eligibility-to-selection", "eligible", "selected"),
               ("selection-to-submit", "selected", "submit_done"),
               ("verify", "verify_start", "verify_done")),
    "slot": (("slot-gate", "attempt", "entered"), ("slot-owner", "entered", "owner_return")),
}

for root in map(Path, sys.argv[1:]):
    for name in ("A1", "B", "A2"):
        directory = root / name
        groups, _, roles = stages(directory)
        writes = groups["write"][0][0]
        start, stop = writes[0]["selected"], writes[-1]["write_done"]
        with (directory / "worker-jit.csv").open(encoding="utf-8-sig", newline="") as f:
            events = list(csv.DictReader(f))
        by_thread = collections.defaultdict(list)
        caller = collections.defaultdict(set)
        for event in events:
            tick, tid, method = int(event["tick"]), int(event["tid"]), event["method"]
            if event["event"] == "start" and start <= tick <= stop and not TARGET.search(method):
                by_thread[tid].append((tick, method))
                if tid in roles:
                    caller[roles[tid]].add(method)

        joined = collections.defaultdict(list)
        for group, definitions in STAGES.items():
            for records, meta in groups[group]:
                events = sorted(by_thread[meta["tid"]])
                if not events:
                    continue
                ticks, methods = zip(*events)
                for stage, begin, end in definitions:
                    for row in records:
                        if row[end] <= row[begin] or row[end] < start:
                            continue
                        left, right = bisect_left(ticks, row[begin]), bisect_right(ticks, row[end])
                        if left == right:
                            continue
                        elapsed = (row[end] - row[begin]) * 1_000_000 / meta["frequency"]
                        joined[group + "/" + stage].append({
                            "elapsed_us": round(elapsed, 1), "frame": row.get("frame"),
                            "epoch": row.get("epoch"), "net_seq": row.get("net_seq"),
                            "jit_starts": methods[left:right]})
        result = {"active_non_target_methods": {r: sorted(methods) for r, methods in caller.items()},
                  "application_brackets": {label: {"count": len(rows), "longest": max(rows, key=lambda r: r["elapsed_us"])}
                                           for label, rows in joined.items()}}
        print(f"::notice title={root.name} {name} additional active JIT::" + json.dumps(result, separators=(",", ":")))
