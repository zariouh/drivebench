"""Report exact native IPC distributions after first-use work, and retain compact ranges."""
import json
from pathlib import Path
import sys

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "ipc-boundaries"))
from analyze import analyze, key, load


def announce(leg, title, value):
    payload = json.dumps(value, separators=(",", ":"))
    if len(payload) > 3950:
        raise ValueError(f"oversize notification {leg} {title}")
    print(f"::notice title={leg} {title}::{payload}")


def tails(path, writes):
    frequency = int(load(path / "startup.csv")[1][0]["frequency"])
    reads = load(next(path.glob("ipc-read-*.csv")), True)[1]
    outputs = load(next(path.glob("ipc-output-*.csv")), True)[1]
    idx = {key(row): i for i, row in enumerate(reads)}
    writer = {key(row): row for row in writes}
    send = {row["seq"]: row["send_us"] for row in load(path / "sender.csv")[1]}
    us = lambda start, stop: round((stop - start) * 1_000_000 / frequency, 1)
    pending = []
    for w in (row for row in writes if row["pending_calls"]):
        i = idx[key(w)]
        r, previous = reads[i], reads[i - 1]
        pending.append({"frame": w["frame"], "net_seq": w["net_seq"], "epoch": w["epoch"],
                        "write_api_to_pending_us": us(w["api"], w["pending"]),
                        "writer_pending_wait_us": us(w["pending"], w["wait_return"]),
                        "prior_read_processed_to_write_us": us(previous["process_done"], w["write_start"]),
                        "read_start_from_write_start_us": us(w["write_start"], r["read_start"]),
                        "write_return_from_read_return_us": us(r["read_done"], w["write_done"])})
    candidates = [(a, b) for a, b in zip(outputs, outputs[1:]) if a["epoch"] == b["epoch"] and
                  key(a) in writer and key(b) in writer and writer[key(a)]["net_seq"] in send and writer[key(b)]["net_seq"] in send]
    a, b = max(candidates, key=lambda pair: pair[1]["verify_done"] - pair[0]["verify_done"])
    wa, wb = writer[key(a)], writer[key(b)]
    ra, rb = reads[idx[key(a)]], reads[idx[key(b)]]
    gap = {"frames": [a["frame"], b["frame"]], "net_sequences": [wa["net_seq"], wb["net_seq"]],
           "peer_send_gap_us": send[wb["net_seq"]] - send[wa["net_seq"]],
           "receiver_admission_gap_us": wb["accepted_us"] - wa["accepted_us"],
           "receiver_selection_gap_us": us(wa["selected"], wb["selected"]),
           "Host_read_gap_us": us(ra["read_done"], rb["read_done"]),
           "Host_selection_gap_us": us(a["selected"], b["selected"]),
           "Host_completion_gap_us": us(a["verify_done"], b["verify_done"])}
    return {"pending_writes": pending, "largest_matched_fresh_gap": gap}


directory = Path(sys.argv[1])
for leg in ("A1", "B", "A2"):
    path = directory / leg
    whole = json.loads((directory / "jit-readiness-report.json").read_text())[leg]
    writes = load(next(path.glob("ipc-write-*.csv")), True)[1]
    stable = analyze(path, start_after=writes[129]["selected"])
    metrics = stable["metrics"]
    groups = (
        ("writer", ("selection_to_read", "admission_to_selection", "writer_selection_gate", "encoding",
                    "writer_validation_gate", "write_call", "write_return_to_read_signed")),
        ("Host", ("reader_processing", "reader_decode", "reader_admission_gate", "movement_selection", "submit", "verify")),
    )
    for title, names in groups:
        values = {name: metrics[name] for name in names}
        if title == "writer":
            values.update(tails(path, writes))
        announce(leg, f"post-eviction {title}", values)
    jvm = whole["compact"]["jvm"]
    windows = whole["compact"]["windows"]
    announce(leg, "workload and resources", {
        "whole_window_seconds": whole["steady_seconds"],
        "after_eviction_seconds": stable["steady_seconds"], "frames": stable["frames"],
        "sender": jvm["sender_interval"], "lateness": jvm["sender_lateness"],
        "peer_feedback": jvm["feedback_arrival_interval"], "peer_cpu_gc": whole["compact"]["peer_summary"],
        "receiver_cpu_gc": whole["compact"]["receiver_summary"],
        "compact_metrics": {name: windows[name] for name in (
            "fresh_controller_interval", "ipc", "host_selection", "udp_ingress_gap", "feedback_send_interval",
            "feedback_deadline_lateness", "feedback_native_wait_overshoot", "host_read_process"
        )},
        "slots": {name: [r["calls"], r["allocating_calls"], r["allocated_bytes"], r["gate_entry_us"]["maximum_us"]]
                  for name, r in stable["slots"].items() if name.startswith("udp-")},
        "queue": stable["depth_before_take"],
        "trace": {"omitted": sum(lane["omitted"] for lane in stable["coverage"].values()),
                  "write_join": list(stable["tails"][0].items())[:5]},
    })
