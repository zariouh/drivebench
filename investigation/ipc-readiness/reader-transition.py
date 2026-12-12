"""Correlate the repeatable 10,000th-frame reader gap with same-thread scheduler and CLR events."""
import csv
import json
from pathlib import Path
import sys

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "ipc-boundaries"))
from analyze import key, load, sched

path = Path(sys.argv[1])
w_meta, writes = load(next(path.glob("ipc-write-*.csv")), True)
frequency = int(w_meta[1])
w = next(row for row in writes if row["frame"] == 10000)
sidecar = next(path.glob("ipc-read-*.csv"), None)
if sidecar is None:
    host = next(path.glob("drivebench-latency-host-*.csv"))
    with host.open(encoding="utf-8-sig", newline="") as f:
        compact = list(csv.reader(f))
    rpid = next(int(row[1]) for row in compact if row and row[0] == "process")
    rid = next(int(row[2]) for row in compact if row[:2] == ["worker", "ipc-reader"])
    begin, end = w["write_start"] - frequency // 50, w["write_done"] + frequency // 50
    r = None
else:
    r_meta, reads = load(sidecar, True)
    rid, rpid = int(r_meta[3]), int(r_meta[2])
    i = next(i for i, row in enumerate(reads) if key(row) == key(w))
    r, prior = reads[i], reads[i - 1]
    begin, end = prior["process_done"], r["read_done"]
us = lambda delta: round(delta * 1_000_000 / frequency, 1)
jit = []
for row in csv.DictReader((path / "worker-jit.csv").open(encoding="utf-8-sig", newline="")):
    tick = int(row["tick"])
    if int(row["pid"]) == rpid and begin <= tick <= end:
        jit.append({"tid": int(row["tid"]), "from_write_us": us(tick - w["write_start"]),
                    "event": row["event"], "method": row["method"]})
result = {"frame": w["frame"], "network": w["net_seq"], "epoch": w["epoch"], "reader_tid": rid,
          "writer_tid": int(w_meta[3]), "write_call_us": us(w["write_done"] - w["write_start"]),
          "writer_wait_us": us(w["wait_ticks"]), "write_pending_calls": w["pending_calls"],
          "jit": jit, "kernel": (path / "scheduler-coverage.txt").read_text().strip(),
          "jit_coverage": (path / "jit-coverage.txt").read_text().strip()}
if r is not None:
    spans = {rid: [("reader-gap", begin, r["read_start"])]}
    dispatch = sched(path, frequency, begin, end, spans)["overlaps_us"]
    result.update(write_to_read_us=us(r["read_done"] - w["write_start"]),
                  prior_processed_to_write_us=us(w["write_start"] - begin),
                  write_to_read_start_us=us(r["read_start"] - w["write_start"]),
                  reader_gap_dispatch=dispatch)
(path / "reader-transition.json").write_text(json.dumps(result, indent=2))
print("::notice title=Frame 10000 ETW::" + json.dumps(result, separators=(",", ":")))
