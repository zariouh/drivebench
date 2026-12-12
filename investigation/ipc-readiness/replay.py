"""Summarize fresh-process IPC readiness comparisons and steady-state sidecars."""
import argparse
import collections
import csv
import json
from pathlib import Path
import sys

from targets import TARGET

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "ipc-boundaries"))
from analyze import analyze, key, load


def read_text(path):
    return path.read_text(encoding="utf-8-sig").strip()


def timing(directory, mode, report):
    startup = load(directory / "startup.csv")[1][0]
    frequency = startup["frequency"]
    t0 = int(read_text(directory / "launch-tick.txt"))
    duration = lambda a, b: round((b - a) * 1_000_000 / frequency, 1)
    result = {name + "_us": duration(t0, tick) for name, tick in startup.items() if name != "frequency"}
    if mode not in ("ready-cold", "ready-steady") and directory.name != "B":
        return result, None

    prep_path = next(directory.glob("ipc-prepare-*.csv"))
    prep_header, prep_rows = load(prep_path, True)
    prep, = prep_rows
    w_header, writes = load(next(directory.glob("ipc-write-*.csv")), True)
    r_header, reads = load(next(directory.glob("ipc-read-*.csv")), True)
    wi, pid = int(w_header[3]), int(w_header[2])
    assert prep_header[1:4] == w_header[1:4] and prep_header[6] == w_header[6] == r_header[6]
    assert not prep["already_prepared"] and prep["done"] <= startup["owner_neutral"] <= writes[0]["selected"]
    assert prep["enabled"] == (directory.name == "B")
    result.update(prepare_us=duration(prep["start"], prep["done"]),
                  launch_to_first_armed_selection_us=duration(t0, writes[0]["selected"]))
    jits = []
    other_roles = collections.Counter()
    jit_file = directory / "worker-jit.csv"
    if mode == "ready-cold":
        with jit_file.open(encoding="utf-8-sig", newline="") as f:
            for row in csv.DictReader(f):
                if int(row["pid"]) == pid and int(row["tid"]) == wi:
                    row["tick"] = int(row["tick"])
                    jits.append(row)
        roles = {}
        for kind, headers in report["compact"]["headers"].items():
            process = next(record[1] for record in headers if record[0] == "process")
            roles.update({(process, record[2]): record[1] for record in headers if record[0] == "worker"})
        with jit_file.open(encoding="utf-8-sig", newline="") as f:
            for row in csv.DictReader(f):
                if row["event"] != "start" or int(row["tick"]) < writes[0]["selected"]:
                    continue
                other_roles[roles.get((row["pid"], row["tid"]), "non-worker")] += 1

    lookup = {key(row): row for row in reads}
    def observe(index):
        w = writes[index]
        r = lookup.get(key(w))
        return dict(index=index, frame=w["frame"], network=w["net_seq"], epoch=w["epoch"], session=w["session"],
                    select_to_encode_us=duration(w["selected"], w["encode_start"]),
                    encode_to_write_us=duration(w["encode_start"], w["write_start"]),
                    write_call_us=duration(w["write_start"], w["write_done"]),
                    write_to_read_us=duration(w["write_start"], r["read_done"]) if r else None,
                    selection_to_read_us=duration(w["selected"], r["read_done"]) if r else None,
                    reader_pending_before_write=bool(r and 0 < r["pending"] < w["write_start"]),
                    jit=[e["event"] + " " + e["method"] for e in jits if w["selected"] <= e["tick"] <= w["write_start"]])

    assert len(writes) > 129 and len({row["epoch"] for row in writes[:130]}) == 1
    first = {"frames": [observe(i) for i in (0, 127, 128, 129)],
             "writer_targets": [{"method": row["method"], "event": row["event"],
                                 "from_prepare_start_us": duration(prep["start"], row["tick"]),
                                 "in_warmup": prep["start"] <= row["tick"] <= prep["done"],
                                 "before_first_armed": row["tick"] < writes[0]["selected"]}
                                for row in jits if TARGET.search(row["method"])],
             "non_writer_active_jit_starts_by_role": dict(other_roles)}
    if mode == "ready-cold":
        first.update(kernel=read_text(directory / "scheduler-coverage.txt"), jit=read_text(directory / "jit-coverage.txt"))
    return result, first


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("root", type=Path)
    parser.add_argument("mode")
    args = parser.parse_args()
    root, mode = args.root, args.mode
    results, mistakes = {}, []
    for name in ("A1", "B", "A2"):
        directory = root / name
        if not (directory / "window.txt").is_file():
            mistakes.append(f"{name}: incomplete run")
            continue
        report = analyze(directory)
        startup, first = timing(directory, mode, report)
        report.update(startup=startup, first_use=first,
                      trace_budget=[read_text(p) for p in sorted(directory.glob("ipc-coverage-*.txt"))],
                      slot_probe=read_text(directory / "slot-probe.txt"))
        results[name] = report
        compact = report["compact"]
        print(f"::notice title={name} configuration and readiness::" + json.dumps({
            "startup": startup, "duration_s": report["steady_seconds"], "peer_hz": compact["armed_send_hz"],
            "peer": compact["peer_summary"], "receiver": compact["receiver_summary"], "ingress": compact["ingress"],
            "slot_probe": report["slot_probe"], "trace_budget": report["trace_budget"],
            "frames": report.get("frames"), "queue": report.get("depth_before_take")}, separators=(",", ":")))
        print(f"::notice title={name} comparable metrics::" + json.dumps(
            {label: v for label, v in compact["windows"].items()}, separators=(",", ":")))
        if mode == "ready-cold":
            print(f"::notice title={name} ETW first-use::" + json.dumps(first, separators=(",", ":")))
            starts = [row for row in first["writer_targets"] if row["event"] == "start"]
            if (len({row["method"] for row in starts}) != 4 or
                    any(row["in_warmup"] != (name == "B") for row in starts)):
                mistakes.append(f"{name}: incomplete JIT inventory or unexpected compilation boundary")
        if "metrics" in report and mode != "ready-cold":
            print(f"::notice title={name} IPC stage distributions::" + json.dumps(
                {"metrics": report["metrics"], "slots": report["slots"], "tails": report["tails"][:2]}, separators=(",", ":")))
    (root / "jit-readiness-report.json").write_text(json.dumps(results, indent=2))
    if mistakes:
        raise SystemExit("; ".join(mistakes))


if __name__ == "__main__":
    main()
