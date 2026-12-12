"""Check where the one-time first-eviction interval occurs, with optional worker JIT events."""
import csv
import json
import sys
from pathlib import Path
from analyze import load, key

for directory in sorted(Path(sys.argv[1]).iterdir()):
    files = list(directory.glob("ipc-write-*.csv"))
    if not files:
        continue
    meta, writes = load(files[0], True)
    _, reads = load(next(directory.glob("ipc-read-*.csv")), True)
    tid, frequency = int(meta[3]), int(meta[1])
    lookup = {key(r): r for r in reads}
    jits = []
    path = directory / "worker-jit.csv"
    if path.exists():
        with path.open(encoding="utf-8-sig") as f:
            jits = [r for r in csv.DictReader(f) if int(r["tid"]) == tid]

    def duration(a, b):
        return (b-a)*1_000_000 // frequency

    def observe(w):
        r = lookup.get(key(w))
        return {
            "seq": w["frame"], "net_seq": w["net_seq"],
            "selection_to_encode": duration(w["selected"], w["encode_start"]),
            "encode_to_write": duration(w["encode_start"], w["write_start"]),
            "write_call": duration(w["write_start"], w["write_done"]),
            "write_to_read": duration(w["write_start"], r["read_done"]) if r else None,
            "host_pending_before_write": r["pending"] != 0 and r["pending"] < w["write_start"] if r else None,
            "jit_in_selection_to_write": [f'{e["event"]} {e["method"]}' for e in jits
                                          if w["selected"] <= int(e["tick"]) <= w["write_start"]],
        }

    data = [observe(writes[i]) for i in (0, 126, 127, 128, 129, 130) if i < len(writes)]
    print(f"::notice title={directory.name} first mapping eviction::" + json.dumps(data, separators=(",", ":")))
