"""Verify the released binaries with the pinned investigation peer and ETW collector."""
import csv
import json
import re
from pathlib import Path
import sys

sys.path.insert(0, sys.argv[1])
from summarize import leg

root = Path(sys.argv[2])
reference_only = "--integrated-reference" in sys.argv[3:]
phase11 = "--phase11-comparison" in sys.argv[3:]
flavors = ("baseline",) if reference_only else ("baseline", "candidate")
if phase11:
    flavors += ("baseline-repeat",)
for flavor in flavors:
    path = root / flavor

    def read(name):
        return (path / name).read_text(encoding="utf-8-sig")

    snapshot = leg(path)
    events = list(csv.DictReader(read("worker-jit.csv").splitlines()))
    host = next(row[1] for row in snapshot["headers"]["host"] if row[0] == "process")
    writer = next(row[2] for row in snapshot["headers"]["receiver"] if row[:2] == ["worker", "ipc-writer"])
    frequency = int(read("window.txt").split(",")[0])
    first_armed = next(int(row[11]) for row in snapshot["coverage"]["host"] if row[:2] == ["coverage", "HostCompleted"])
    reader = [r["tier"] for r in events if r["pid"] == host and r["event"] == "load"
              and r["method"] == "DriveBench.Host.HostFrameReader.ReadDedicated"]
    targets = []
    for r in events:
        method = r["method"]
        targeted = method.endswith("MonoClock.Ticks") or (
            "System.UInt64" in method and method.endswith((".TryInsert", ".Remove", ".Dequeue")))
        if r["tid"] == writer and targeted and r["event"] == "start":
            targets.append((method, int(r["tick"]) * 1_000_000 // frequency < first_armed))
    summary = {
        "reader": reader, "writer_targets": targets, "slot": read("slot-probe.txt").strip(),
        "rate": snapshot["armed_send_hz"], "resources": snapshot["receiver_summary"],
        "peer": snapshot["peer_summary"], "windows": {k: v for k, v in snapshot["windows"].items() if k in
                          ("ipc", "host_selection", "fresh_controller_interval", "feedback_send_interval")},
        "startup": read("startup.csv").strip(),
        "coverage": read("scheduler-coverage.txt").strip(), "jit": read("jit-coverage.txt").strip(),
    }
    (path / "summary.json").write_text(json.dumps(summary, indent=2))
    print(f"::notice title={flavor} integrated IPC replay::" + json.dumps(summary, separators=(",", ":")))
    assert "events_lost=0" in summary["coverage"] and "omitted=0" in summary["jit"]
    assert snapshot["windows"]["ipc"]["n"] > 10000
    if reference_only or phase11 or flavor == "candidate":
        assert reader == ["Optimized"], reader
        assert len({name for name, _ in targets}) >= 4 and all(early for _, early in targets), targets
        assert "thread_allocated_B=0" in summary["slot"]
        overflows = re.findall(r"\boverflow=(\d+)", snapshot["ingress"])
        assert overflows and all(count == "0" for count in overflows) and "recoveries=0" in summary["peer"]
    else:
        assert "OptimizedTier1OSR" in reader, reader
