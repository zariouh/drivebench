import tempfile
import unittest
from dataclasses import replace
from pathlib import Path

from report import PcRow, analyze, clock_range, percentiles, read_trace


class LatencyReportTest(unittest.TestCase):
    def test_full_session_rows_join_in_both_directions(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            android, receiver, host = (root / f"{name}.csv" for name in ("android", "receiver", "host"))
            android.write_text(
                "drivebench-latency-v1,android\n"
                "build,0.3.55,revision\n"
                "send,7,1,110000,0,110000,0,110002,110003,110004,110010,110000,110000,1\n"
                "coverage,0,1,0,81920\n"
                "feedback,7,4,130000,130020,130040,1,0\n"
                "gyro,7,108000,109000,0,0,0,1\n"
                "feedbackWarning,7,0,135000,0,0,0,1\n"
                "event-coverage,3,0,163840\n", encoding="utf-8")
            receiver.write_text(
                "drivebench-latency-v1,receiver\n"
                "build,0.3.32+revision\n"
                "Receiver,7,1,,1011000,1011100,1011200,1011300,1011400,899900,900100,7\n"
                "FeedbackSent,7,4,,1011400,1024000,1024200,1,0,1020000,0,0\n"
                "Receiver,7,2,,1081000,1134757,1134800,1134900,1134952,899900,900100,3078\n"
                "coverage,3,196608\n", encoding="utf-8")
            host.write_text(
                "drivebench-latency-v1,host\n"
                "HostTransition,0,5,pipe,1025000,1026000,1,0,0,0,0,16\n"
                "HostSlowReport,0,5,pipe,1030000,1030100,1040000,0,0,0,0,5\n"
                "HostGap,0,5,pipe,1000000,1090000,1001000,1041000,1070000,1071000,1072000,258\n"
                "coverage,3,196608\n", encoding="utf-8")
            report = analyze([android, receiver, host])
            self.assertEqual(report.metrics["PC socket read → admission worker (ingress queue)"], [100, 53757])
            self.assertEqual(report.metrics["PC feedback due → socket send"], [4000])
            self.assertEqual(report.metrics["Android feedback receipt → authentication"], [20])
            self.assertEqual(report.metrics["Android gyro hardware timestamp → callback"], [1000])
            low, high = report.ranges["PC feedback socket submission → Android socket receipt estimate"][0]
            self.assertLess(low, 5800)
            self.assertGreater(high, 6000)
            self.assertEqual(report.coverage["PC PacketAge rejections"], 1)
            self.assertEqual(report.coverage["Host submitted lease state 0 / Start True"], 1)
            self.assertEqual(report.metrics["Host long completion interval"], [90000])
            self.assertEqual(report.metrics["Host last wait overdue within long interval"], [29000])
            self.assertEqual(report.metrics["Host slow unpaired report, readback and completion"], [9900])
            self.assertEqual(report.coverage["rendered Android feedback warning transitions"], 1)
            android.write_text(android.read_text(encoding="utf-8").replace("event-coverage,3", "event-coverage,4"),
                               encoding="utf-8")
            with self.assertRaisesRegex(ValueError, "truncated Android event export"):
                read_trace(android)

    def test_clock_origins_send_interval_and_missing_sync(self):
        rx = PcRow(1018000, 1018100, 1018200, 1018300, 1018400, 899500, 900500, 3)
        interval = clock_range(rx.a, 115000, 115300, rx)
        self.assertLessEqual(interval[0], 2800)
        self.assertGreaterEqual(interval[1], 2800)
        self.assertIsNone(clock_range(rx.a, 120000, 120300, rx))
        self.assertIsNone(clock_range(rx.a, 115000, 115300, replace(rx, flags=1)))

    def test_send_return_can_follow_pc_read(self):
        rx = PcRow(1015100, 1015120, 1015140, 1015160, 1015180, 900000, 900000, 3)
        low, high = clock_range(rx.a, 115000, 115300, rx)
        self.assertEqual(low, 0)
        self.assertGreaterEqual(high, 100)

    def test_percentiles(self):
        self.assertEqual(percentiles([1000, 2000, 3000, 4000]), "2.500  4.000  4.000  4.000")

    def test_host_selection_and_movement_floor_are_optional(self):
        with tempfile.TemporaryDirectory() as directory:
            path = Path(directory) / "host.csv"
            path.write_text("drivebench-latency-v1,host\n"
                "HostRead,0,1,pipe,1000,0,0,0,0,0,0,1\n"
                "HostSubmit,0,1,pipe,4000,4100,4200,3900,3500,3700,4,3\n"
                "HostRead,0,2,pipe,5000,0,0,0,0,0,0,1\n"
                "HostSubmit,0,2,pipe,5100,5200,5300,0,0,0,0,1\n"
                "coverage,4,8192\n", encoding="utf-8")
            report = analyze([path])
            self.assertEqual(report.metrics["Host read → ViGEm call"], [3000, 100])
            self.assertEqual(report.metrics["Host read → ViGEm report selection"], [2900])
            self.assertEqual(report.metrics["Host ViGEm report selection → call"], [100])
            self.assertEqual(report.metrics["Host ViGEm report selection → submission"], [200])
            self.assertEqual(report.metrics["Host ViGEm report eligible → selected"], [200])
            self.assertEqual(report.metrics["Host ViGEm movement spacing remaining at read"], [2500])
            self.assertEqual(report.coverage["submissions with precise movement timer available"], 1)
            self.assertEqual(report.coverage["precise timer wake signals by last matched host submission"], 4)

    def test_session_join_and_coalescing_with_independent_clocks(self):
        with tempfile.TemporaryDirectory() as directory:
            def trace(name, body):
                path = Path(directory) / f"{name}.csv"
                path.write_text(f"drivebench-latency-v1,{name}\n" + body, encoding="utf-8")
                return path

            android = trace("android",
                "publication,113000,111000,3\n"
                "send,7,1,113000,113000,114000,0,114050,114200,114300,114400,112900,111000,1\n"
                "send,7,2,114500,113000,115000,1000,115050,115200,115300,115400,112900,111000,1\n"
                "send,9,2,0,0,115000,0,115050,115200,115300,115400,114400,114400,1\n"
                "coverage,1,3,0,8192\n")
            receiver = trace("receiver",
                "Receiver,7,1,,1015000,1015100,1015200,1015300,1015400,899000,901000,7\n"
                "Receiver,7,2,,1016000,1016100,1016200,1016300,1016400,899000,901000,7\n"
                "Bridge,7,2,pipe-a,42,1016500,1016800,0,0,0,0,0\n"
                "Receiver,9,2,,1016100,1016200,1016300,1016400,1016500,0,0,4\n"
                "coverage,4,8192\n"
                "Bridge,9,2,partially-written")
            host = trace("host",
                "HostRead,0,42,pipe-a,1016700,0,0,0,0,0,0,1\n"
                "coverage,1,8192\n"
                "HostSubmit,0,42,pipe-a,1019000,1019100,1019350,0,0,0,0,0\n"
                "HostSubmit,0,42,unrelated-pipe,1019000,1019200,0,0,0,0,0,1\n"
                "coverage,3,8192\n")
            report = analyze([android, receiver, host], target_hz=60)
            self.assertEqual(report.metrics["PC authenticated arrival gap"], [1000])
            self.assertEqual(report.metrics["PC arrival spacing variation relative to Android submission"], [0])
            self.assertEqual(report.coverage["Android armed submissions reusing the previous snapshot"], 1)
            self.assertEqual(report.coverage["Android UDP submission gaps below 75% of target period"], 1)
            self.assertEqual(report.coverage["PC arrival gaps below 75% of target period"], 1)
            self.assertEqual(len(read_trace(receiver)[1]), 4)
            self.assertEqual(report.metrics["Touch callback → snapshot publication"], [2000])
            self.assertEqual(report.metrics["Touch callback → first UDP submission carrying it"], [3400])
            self.assertEqual(report.metrics["PC input accepted → host read"], [300])
            self.assertEqual(report.metrics["Host read → dry-run backend submission"], [2400])
            self.assertEqual(report.metrics["dry-run backend readback and completion"], [250])
            self.assertNotIn("ViGEm readback and completion", report.metrics)
            self.assertEqual(report.coverage["eligible Android callbacks coalesced before publication"], 2)
            self.assertEqual(report.coverage["PC accepted armed inputs without captured pipe write"], 1)
            self.assertEqual(report.coverage["authenticated inputs rejected by admission"], 1)
            self.assertEqual(report.coverage["touch publications matched through backend submission"], 1)
            self.assertNotIn("Touch callback → first ViGEm submission estimate", report.ranges)
            low, high = report.ranges["Touch callback → first dry-run backend submission estimate"][0]
            self.assertLessEqual(low, 8100)
            self.assertGreaterEqual(high, 8100)
            self.assertEqual(report.coverage[
                "Android socket submission → PC socket read estimate omitted (clock estimate unavailable or inconsistent)"], 1)


if __name__ == "__main__":
    unittest.main()
