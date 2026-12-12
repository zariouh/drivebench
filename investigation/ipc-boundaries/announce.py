import json
from pathlib import Path
import sys

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "cross-phase"))
from annotate import annotate

out = Path("cross-phase-evidence")
name = sys.argv[1]
p = out / "boundaries.json"
if p.exists() and (leg := json.loads(p.read_text()).get(name)):
    compact = leg.get("compact", {})
    for key in ("windows", "jvm"):
        if key in compact:
            annotate(f"{name} {key}", json.dumps(compact[key], separators=(",", ":")))
    for key in ("frames", "metrics", "depth_before_take"):
        if key in leg:
            annotate(f"{name} {key}", json.dumps(leg[key], separators=(",", ":")))
    if slots := leg.get("slots"):
        aggregate = {k: v for k, v in slots.items() if not k.startswith("control-")}
        annotate(f"{name} slots", json.dumps(aggregate, separators=(",", ":")))
    if "tails" in leg:
        top = leg["tails"][:3]
        annotate(f"{name} tails", json.dumps(top, separators=(",", ":")))
    if scheduler := leg.get("scheduler"):
        subset = {k: v for k, v in scheduler.items() if k != "residency"}
        annotate(f"{name} scheduler", json.dumps(subset, separators=(",", ":")))
    if compact:
        annotate(f"{name} setup", json.dumps({k: compact[k] for k in ("armed_send_hz","peer_summary","receiver_summary")}))
    if "error" in leg:
        annotate(f"{name} failure", leg["error"])
