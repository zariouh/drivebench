"""Verify the effective Host policy separately in the initial process and both replacements."""
import csv
import json
from pathlib import Path
import sys

root = Path(sys.argv[1])
policy = sys.argv[2]
config = json.loads((root / "Host.runtimeconfig.json").read_text(encoding="utf-8-sig"))
settings = config["runtimeOptions"].get("configProperties", {})
assert (settings.get("System.Runtime.TieredCompilation", True) is (policy != "C"))
assert (settings.get("System.Runtime.TieredCompilation.QuickJitForLoops", True) is (policy != "B"))
pids = [r["pid"] for r in csv.DictReader((root / "processes.csv").open(encoding="utf-8-sig")) if r["role"] == "host"]
assert len(set(pids)) == 3
events = list(csv.DictReader((root / "worker-jit.csv").open(encoding="utf-8-sig")))
effective = {}
for pid in pids:
    host = [r for r in events if r["pid"] == pid]
    flags = [r["tier"] for r in host if r["event"] == "settings"]
    reader = [r["tier"] for r in host if r["event"] == "load" and
              r["method"] == "DriveBench.Host.HostFrameReader.ReadDedicated"]
    assert reader, f"Missing reader tier for Host {pid}"
    if policy == "A":
        assert reader[0].startswith("QuickJitted"), (pid, reader)
    else:
        assert not any("QuickJitted" in tier or "OSR" in tier for tier in reader), (pid, reader)
    if policy == "B":
        # The runtime may emit its one-time settings event before the ETW provider sees it.
        assert all("QuickJitForLoops" not in f for f in flags), (pid, flags)
        assert any(row["event"] == "load" and row["tier"].startswith("QuickJitted") for row in host), pid
    elif policy == "C":
        assert all("QuickJit" not in f for f in flags), (pid, flags)
    effective[pid] = {"settings": flags, "reader_tier": reader}
assert "events_lost=0" in (root / "scheduler-coverage.txt").read_text()
assert "omitted=0" in (root / "jit-coverage.txt").read_text()
(root / "package-policy.json").write_text(json.dumps(effective, indent=2))
print("::notice title=Effective packaged policy::" + json.dumps(effective,separators=(",",":")))
