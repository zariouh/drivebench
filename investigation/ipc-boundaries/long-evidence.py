"""Inspect retained exceptions and worker CPU after each completed five-minute bracket."""
import csv
import json
from pathlib import Path
import sys

root = Path(sys.argv[1])
for out in sorted(x for x in root.iterdir() if x.is_dir()):
    result = {"errors": {}}
    for name in ("status.txt", "receiver.stderr", "jvm.stderr"):
        path = out / name
        if path.exists() and path.stat().st_size:
            result["errors"][name] = path.read_text(encoding="utf-8-sig").strip()[:600]
    report = root / "summary.json"
    if not report.exists():
        continue
    leg = json.loads(report.read_text()).get(out.name)
    if leg is None:
        print(f"::notice title={out.name} retained evidence::" + json.dumps(result, separators=(",", ":")))
        continue
    role = {}
    for process in leg["headers"]:
        for line in leg["headers"][process]:
            if line[0] == "worker":
                role[process,line[2]] = line[1]
    cpu = {}
    with (out/"thread-cpu.csv").open(encoding="utf-8-sig", newline="") as f:
        for row in csv.DictReader(f):
            owner = role.get((row["process"],row["tid"]))
            if owner:
                cpu[owner] = float(row["cpu_ms"])
    result["role_cpu_ms"] = cpu
    with (out/"sender.csv").open(encoding="utf-8-sig", newline="") as f:
        armed = [{k:int(v) for k,v in row.items()} for row in csv.DictReader(f) if row["armed"] == "1"]
    result["sender_gap_peaks"] = [
        {"udp_seq":b["seq"], "gap_us":b["send_us"]-a["send_us"],
         "wake_us_after_deadline":b["awake_us"]-b["due_us"],
         "prior_socket_us":a["returned_us"]-a["send_us"],
         "prior_socket_return_to_deadline_us":b["due_us"]-a["returned_us"],
         "wake_to_snapshot_us":b["plan_us"]-b["awake_us"],
         "before_socket_us":b["send_us"]-b["plan_us"]}
        for a,b in sorted(zip(armed,armed[1:]),key=lambda x:x[1]["send_us"]-x[0]["send_us"],reverse=True)[:3]]
    result["transport_hash"] = json.loads((out/"transport.json").read_text(encoding="utf-8-sig"))["Hash"]
    host_cov = next(r for r in leg["coverage"]["host"] if r[0]=="coverage" and r[1]=="HostCompleted")
    result["armed_host_duration_s"] = round((int(host_cov[12])-int(host_cov[11]))/1e6, 4)
    result["capture"] = {
        stage: [r for entries in leg["coverage"].values() for r in entries
                if r[0]=="coverage" and r[1]==stage]
        for stage in ("Receiver","Bridge","HostRead","HostCompleted","HostMovementWait","FeedbackSent")}
    details = [(r[1],int(r[3]),list(map(int,r[5:]))) for source in leg["tails"].values() for r in source]
    bridge = {v[0]: v for name, seq, v in details if name=="Bridge"}
    reader = {seq: v for name, seq, v in details if name=="HostRead"}
    windows = []
    for seq,v in sorted(reader.items(), key=lambda x:x[1][0]-x[1][1], reverse=True)[:8]:
        older=reader.get(seq-1)
        bw=bridge.get(seq)
        windows.append({
            "frame":seq, "ipc_us":v[0]-v[1], "read_process_us":v[2]-v[0],
            "preceding_read_process_us":None if older is None else older[2]-older[0],
            "selection_to_write_us":None if bw is None else bw[1]-v[1],
            "write_call_us":None if bw is None else bw[2]-bw[1]})
    result["retained_reader_events"] = windows
    result["retained_active_completion_events"] = [
        {"frame":seq,"completion_gap_us":v[5],"fresh_gap_us":v[6],"submit_us":v[1]-v[0],"verify_us":v[2]-v[1]}
        for _, seq, v in sorted((r for r in details if r[0]=="HostCompleted" and r[2][6]>0),
                                  key=lambda x: x[2][6], reverse=True)[:6]]
    result["retained_input_events"] = [{"udp_seq":seq,"arrival_gap_us":v[5],"ingress_queue_us":v[1]-v[0],"flags":v[-1]}
                                      for _,seq,v in sorted((r for r in details if r[0]=="Receiver"),
                                                            key=lambda x:x[2][5],reverse=True)[:8]]
    print(f"::notice title={out.name} retained evidence::" + json.dumps(result, separators=(",", ":")))
