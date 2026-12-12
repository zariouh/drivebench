"""Report exact native IPC distributions after first-use work, and retain compact ranges."""
import json
from pathlib import Path
import sys

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "ipc-boundaries"))
from analyze import analyze, load


def announce(leg, title, value):
    payload = json.dumps(value, separators=(",", ":"))
    if len(payload) > 3950:
        raise ValueError(f"oversize notification {leg} {title}")
    print(f"::notice title={leg} {title}::{payload}")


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
        announce(leg, f"post-eviction {title}", {name: metrics[name] for name in names})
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
