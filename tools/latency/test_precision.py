import io
import tempfile
from pathlib import Path
from zipfile import ZipFile
from unittest.mock import patch
import unittest
from contextlib import redirect_stdout

from injection import Row
from precision import main, Clock, measure, axes, incidents, read_windows, android
from test_injection import fixture


class PrecisionTests(unittest.TestCase):
    def test_sender_summary(self):
        from precision import sender_summary
        output = io.StringIO()
        with redirect_stdout(output):
            sender_summary([(1,1,0,0,0,100,101), (1,2,100,5100,0,2100,2101),
                            (1,4,500,9000,0,9100,9101)],
                           [(1,1,100,1000), (1,257,500100,10001000)])
        self.assertIn("Hz 500.0", output.getvalue())
        self.assertIn("lateness us (1, 5.0", output.getvalue())
        self.assertIn("one core 2.0", output.getvalue())

    def test_filtered_switch_windows(self):
        from precision import filtered_switch_windows
        def pair(a, b, n):
            return (a,b,"controller-output",0,0,5,6,None,("idle",8,0,n))
        pairs = [pair(10,50,100), pair(100,200,7), pair(220,300,0),
                 pair(350,400,3), pair(9000000,9000300,800)]
        self.assertEqual(list(filtered_switch_windows(pairs, 5)), [(50,100,7),(300,350,3)])
        self.assertEqual(list(filtered_switch_windows(pairs, 0)), [])

    def test_backend(self):
        from precision import backend_parts
        sub = Row(2,864,"test",100,190,0,0,0,0,105,4)
        end = Row(0,864,"test",100,180,220,98,0,0,173,1281)
        self.assertEqual(backend_parts(sub,end),(5,68,7,10,30))
        self.assertIsNone(backend_parts(sub,end._replace(seq=865)))
        self.assertIsNone(backend_parts(sub,end._replace(g=103)))
        self.assertIsNone(backend_parts(sub._replace(g=0),end._replace(g=0)))

    def test_late_gap(self):
        from precision import duration_us, reception_bursts
        self.assertEqual(duration_us({}),15000000)
        self.assertEqual(duration_us({"db11-duration":[["45000000"]]}),45000000)
        rows = []
        for seq,rx in [(1,100),(2,17100),(3,17140),(5,17180)]:
            for name,stamp in (("Receiver",rx),("Phone",seq*2000)):
                rows.append((name,Row(1,seq,"",stamp,0,0,0,0,0,0,7)))
        self.assertEqual(list(reception_bursts(rows)),[(2,17000,2000,2,40,2000)])

    def test_wakes_and_gc(self):
        from precision import wake_samples, gc_brackets
        ipc = [(1,2,"release"),(3,4,"signaled"),(5,50,"signaled"),(10,13,"set"),
               (20,22,"set"),(60,65,"timeout"),(66,100,"signaled"),(77,80,"release")]
        self.assertEqual(list(wake_samples(ipc)), [(40,2),(23,1)])
        etw = [(t,k,1,32,0) for t,k in enumerate((7,16,12,13,17,8))]
        self.assertFalse(list(gc_brackets(etw[:-1])))
        self.assertEqual(list(gc_brackets(etw))[0][1]["tid"],32)
        self.assertFalse(list(gc_brackets([*etw[:3], (3,13,2,32,0), *etw[4:]])))

    def test_scheduler(self):
        from precision import scheduler_intervals
        switches = [(100,1,42,1,289),(22219,2,42,2,(26<<16)|(8<<10)|(9<<4)|2),
                    (23000,1,42,2,1286),(23900,3,42,2,0),(24000,2,42,3,0),
                    (25000,1,42,3,1286),(26000,2,42,1,0)]
        rows = scheduler_intervals(switches,{42:"ipc-writer"})
        self.assertEqual([r[7] for r in rows],[22119,100,None])
        self.assertEqual(rows[0][8], ("untracked",8,9,26))
        self.assertFalse(scheduler_intervals([(0,-3,4,5,4),(7000000,1,42,1,289),
                                               (8000100,2,42,1,0)],{42:"ipc-writer"},10))

    def test_presentation(self):
        from precision import presentation
        meta = {"db11-preview":[["frozen"]], "db11-window":[["kernel","100"]],
                "db11-symbol":[["1","DigitalPacket.Valid"],["2","GlyphRun"]],
                "db11-alloc":[["label-measure","4","123","127","20","90"]]}
        rows = [("IngressDrop", Row(1,18,"",80,17,1,1,96,0,0,0)),
                ("Receiver",Row(1,50,"",120,121,122,131,132,0,0,0)),
                ("DigitalUpdate", Row(1,50,"",132,0,0,62463,0,0,0,0))]
        with redirect_stdout(io.StringIO()) as out:
            presentation(meta, [(124,9,1,3,1),(125,15,2,4,100000)],
                         {3:"udp-admission",4:"wpf"}, rows, [])
        for expected in ["frozen", "GlyphRun", "label-measure", "(4, 'DigitalPacket.Valid')",
                         "(18, -20, 16, 1)"]:
            self.assertIn(expected, out.getvalue())

    def test_causal_bounds_and_drift(self):
        clock = Clock([(990, 1000, 1002, 1022), (1999, 2000, 2000, 2020)], [(1100, 1104)])
        low, high = clock.bounds(1050)
        self.assertAlmostEqual(low, -3.475)
        self.assertAlmostEqual(high, 6.025)
        self.assertLess(clock.bounds(20000)[0], low)
        with self.assertRaises(ValueError):
            Clock([(100, 10, 11, 101)], [(11, 50)])

    def test_replacement_and_event_precision(self):
        clock = Clock([(9900, 9900, 9900, 9910)])
        rx, host = fixture()
        pub = (7, 10005, 10007, 10008, 1, 0, 0, 9999000, 9900001, 20, 30, 1, 2, 10005, 10006)
        send = (8, 2, 7, 10005, 10010, 10011, 10012, 10013, 10014, 10009)
        pubs = {pub[:2]: pub}
        sends = {send[:2]: send}
        m, c = measure(rx, host, pubs, sends, clock)
        self.assertEqual(c["verified changed tuple"], 1)
        self.assertEqual(m["first RX to match"], [38774-10020])
        self.assertAlmostEqual(m["delivery upper"][0], 98.979)
        self.assertAlmostEqual(m["Touch to socket entry lower"][0], 111.968)
        self.assertAlmostEqual(m["Touch to socket entry upper"][0], 113.979)
        self.assertLess(m["Touch to match lower"][0], m["Touch to match upper"][0])
        self.assertEqual(axes((1, 0, 0, 0, -12, 128, 65535)), (-12, 0, 255))
        self.assertNotIn("Touch to match lower", measure(rx, host, {}, sends, clock)[0])
        self.assertNotIn("Touch to match lower", measure(*fixture(False), pubs, sends, clock)[0])
        pubs[pub[:2]] = pub[:11]+(1000000,)+pub[12:]
        self.assertEqual(measure(rx, host, pubs, sends, clock)[0]["delivery lower"], [0])

    def test_coverage(self):
        trace = ("drivebench-latency-minimal-v1,receiver\ndb11-policy,B,immediate\n"
                 "db11-coverage,10,0\ndb11-tail,Receiver,8,1,,9000,9001,9002,9003,9004,0,0,5,1000\n")
        with redirect_stdout(io.StringIO()):
            with self.assertRaises(ValueError):
                read_windows(io.StringIO(trace), "receiver")
            rows, tail, _ = read_windows(io.StringIO(trace+"db11-tail-coverage,1,1\n"), "receiver")
            self.assertEqual(list(incidents(rows, tail)), [("ReceiveFrom", 1, 1000, 9000)])
            with self.assertRaises(ValueError):
                android(io.StringIO("db11-coverage,db11-pub,20,10\n"))

    def test_a2_overlapping_brackets(self):
        rows = [("Receiver", Row(8, 2762, "", 1000, 1028, 1030, 18781, 18787, 0, 0, 7)),
                ("Receiver", Row(8, 2763, "", 18731, 18732, 18733, 18734, 18735, 0, 0, 7))]
        self.assertEqual(list(incidents(rows, [])), [("decode", 2762, 1030, 18781),
                                                    ("ReceiveFrom", 2763, 1000, 18731)])

    def test_paired_zip_and_runtime_overlap(self):
        rx, host = fixture()
        rx += [("ClockExchange", Row(8, 0, "", 9900, 9900, 9900, 9910, 0, 0, 0, 0))]
        with tempfile.TemporaryDirectory() as root:
            output = io.StringIO()
            archive = Path(root)/"DB11.zip"
            phone = Path(root)/"phone.csv"
            with ZipFile(archive, "w") as bundle:
                for role, rows in (("receiver", rx), ("host", host)):
                    data = [f"drivebench-latency-minimal-v1,{role}", "db11-policy,B,immediate",
                            "worker,controller-output,45", "db11-window,kernel,100,40000,2,2",
                            "db11-runtime,5000,0,0,0,0,0,0,0,5010", "db11-runtime,40000,20,1,0,0,0,0,0,40010"]
                    if role == "receiver":
                        data += ["db11-etw,9000,0,1,42,43", "db11-etw,10000,1,45,1,0",
                                 "db11-etw,10400,3,45,2,0", "db11-etw,21000,2,45,1,0",
                                 "db11-etw,40000,-1,0,3,3"]
                    data += [f"db11,{tag}," + ",".join(map(str, row)) for tag, row in rows]
                    data += [f"db11-coverage,{len(rows)},{len(rows)}", "db11-tail-coverage,0,0"]
                    bundle.writestr(f"drivebench-latency-{role}-fixture.csv", "\n".join(data))
            phone.write_text("drivebench-latency-minimal-v1,android\n"
                             "db11-pub,7,10005,10007,10008,1,0,0,9999000,9900001,20,30,1,2,10005,10006\n"
                             "db11-send,8,2,7,10005,10010,10011,10012,10013,10014,10009\n"
                             "db11-coverage,db11-pub,1,1\ndb11-coverage,db11-send,1,1\n")
            with patch("sys.argv", ["precision.py", str(archive), str(phone)]), redirect_stdout(output):
                main()
            self.assertIn("Touch to match upper 1", output.getvalue())
            self.assertIn("10600, None)", output.getvalue())

    def test_affine_clock_sensitivity(self):
        from precision import AffineClock
        clock = AffineClock([(1000, 1000, 1000, 1002),
                             (10001100, 10001000, 10001000, 10001102)], [])
        self.assertTrue(all(9 < s < 11 for s, _ in clock.vertices))
        self.assertLessEqual(clock.bounds(5001000)[0], 50)
        self.assertGreaterEqual(clock.bounds(5001000)[1], 50)
        with self.assertRaises(ValueError):
            AffineClock([(1000, 1000, 1000, 1002)], [(1000, 1)])

    def test_sender_brackets(self):
        from precision import pacing
        sends = {(4,1): (4,1,0,0,0,0,0,80,100,0), (4,2): (4,2,0,0,0,0,0,9000,9100,0)}
        rows = [(4,1,0,0,20,100,150), (4,2,2000000,8000000,8500,9100,9110)]
        self.assertEqual(pacing(rows, sends), [(2,9000,50,2350,6000,500,100)])
        with self.assertRaises(ValueError):
            pacing(rows, {})

    def test_partial_and_manifest(self):
        import json
        import hashlib
        from precision import verified_member
        name = "drivebench-latency-host-42-test.csv.partial"
        data = (b"drivebench-latency-minimal-v1,host\ndb11-policy,B,immediate\n"
                b"db11,HostRead,0,42,fixture,1,2,3,0,0,0,0,1\ndb11,HostSubmit,0")
        for valid in [True, False]:
            manifest = [{"file": name, "bytes": len(data),
                         "sha256": hashlib.sha256(data).hexdigest() if valid else "broken"}]
            with ZipFile(io.BytesIO(), "w") as bundle, redirect_stdout(io.StringIO()):
                bundle.writestr(name, data)
                bundle.writestr("integrity.json", json.dumps(manifest))
                if valid:
                    self.assertEqual(len(verified_member(bundle, "host")[0]), 1)
                else:
                    with self.assertRaises(ValueError):
                        verified_member(bundle, "host")
