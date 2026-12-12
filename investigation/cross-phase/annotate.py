import json
import sys
from pathlib import Path

def annotate(label, text):
    escaped = text.replace("%", "%25").replace("\r", "%0D").replace("\n", "%0A")
    print(f"::notice title={label}::{escaped}")

if __name__ == "__main__":
    output = Path("cross-phase-evidence")
    source = output / "summary.json"
    leg = sys.argv[1]
    if source.exists() and (rows := json.loads(source.read_text()).get(leg)):
        for field in ("windows", "jvm", "coverage", "headers"):
            annotate(f"{leg} {field}", json.dumps(rows[field], separators=(",", ":")))
        for field in ("peer_summary", "receiver_summary", "ingress"):
            annotate(f"{leg} {field}", rows[field])
        annotate(f"{leg} armed_send_hz", str(rows["armed_send_hz"]))
        probe = output / leg / "slot-probe.txt"
        if probe.exists():
            annotate(f"{leg} slot-probe", probe.read_text(encoding="utf-8-sig").strip())
        if leg == "B":
            for name in ("runner-os.json",):
                path = output / name
                if path.exists():
                    annotate(name, path.read_text(encoding="utf-8-sig").strip())
