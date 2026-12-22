"""Synthetic boundaries only. No recorded input or device timing."""
import csv
import tempfile
import unittest
from pathlib import Path
from injection import Row, analyze, load


def fixture(match=True, clock=True):
    rx, host = [], []
    # One changed report is replaced by a repeat before the bridge selects it.
    for seq, axis, stamp in [(1, 0, 9500), (2, 1, 10010), (3, 1, 10020)]:
        rx.append(("Phone", Row(8, seq, "", stamp, stamp-5, stamp-8, 0, axis, 0, 0, 1)))
        rx.append(("Receiver", Row(8, seq, "", stamp+10, 0, 0, 0, stamp+12, -2, 2, 7 if clock else 5)))
    for seq, key, start, end, completed, axis in [
            (1, 57130, 9900, 9990, 10000, 0),
            (3, 57131, 30750, 38735, 38774, 1)]:
        write = 9600 if seq == 1 else 10033
        rx.append(("Bridge", Row(8, seq, "pipe", key, write, write+2, 0, 0, 0, 0, 0)))
        host.append(("HostRead", Row(0, key, "pipe", write+3, 0, 0, 0, 0, 0, 0, 1)))
        if seq == 3:
            host.append(("HostMovementWait", Row(0, key, "pipe", 10037, 11169, 30747, 0, 0, 0, 0, 6)))
        host.append(("HostSubmit", Row(1, key, "pipe", start, end+2, axis, 0, 0, 0, 0, 3)))
        flags = 1 | ((5 if match or seq == 1 else 6) << 8)
        host.append(("HostCompleted", Row(0, key, "pipe", start, end, completed, start-1, 0, 0, 0, flags)))
    return rx, host


class InjectionTests(unittest.TestCase):
    def test_boundaries(self):
        m, c = analyze(*fixture())
        self.assertEqual(c["verified changes"], 1)
        self.assertEqual(c["unbridged"], 1)
        self.assertEqual(m["first receive to XInput"], [38774-10020])
        self.assertEqual(m["intended wait"], [1132])
        self.assertEqual(m["actual wait (including interrupted)"], [20710])
        self.assertEqual(m["timed wake overshoot"], [19578])
        self.assertEqual(m["submission bracket"][-1], 7985)
        self.assertEqual(m["XInput observation bracket"][-1], 37)
        self.assertEqual(m["fresh gap"], [28774])
        self.assertLess(m["snapshot to XInput lower"][0], m["snapshot to XInput upper"][0])

    def test_capture_integrity(self):
        _, rows = fixture()
        with tempfile.TemporaryDirectory() as tmp:
            path = Path(tmp) / "host.csv"
            with path.open("w", newline="") as file:
                writer = csv.writer(file)
                writer.writerow(["drivebench-latency-minimal-v1", "host"])
                writer.writerow(["db11-policy", "A", "production-spacing"])
                for stage, r in rows:
                    writer.writerow(["db11", stage, *r])
            with self.assertRaises(ValueError):
                load(path, "host")
            with path.open("a") as file:
                file.write(f"db11-coverage,{len(rows)},{len(rows)}\n")
            self.assertEqual(load(path, "host"), (("A", "production-spacing"), rows))

    def test_exclusions(self):
        m, c = analyze(*fixture(match=False))
        self.assertFalse(c["verified changes"])
        self.assertNotIn("first receive to XInput", m)
        m, c = analyze(*fixture(clock=False))
        self.assertNotIn("snapshot to XInput lower", m)
        self.assertEqual(c["verified changes"], 1)
        rx, host = fixture()
        del rx[2:4]
        self.assertFalse(analyze(rx, host)[1]["verified changes"])
        rx, host = fixture()
        del host[-2:]
        self.assertEqual(analyze(rx, host)[1]["changes without linked output"], 1)
