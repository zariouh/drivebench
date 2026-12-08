package com.drivebench.controller

import java.io.StringWriter
import java.io.Writer
import java.util.concurrent.CountDownLatch
import java.util.concurrent.Executors
import java.util.concurrent.TimeUnit
import org.junit.Assert.*
import org.junit.Test

class CompactInputDiagnosticsTest {
    private val diagnostics = CompactInputDiagnostics(1_000)
    private val values = floatArrayOf(0f, 0f, 0f, 1f)
    private val driving = SendPlan(2, true, false, phase = DrivePhase.DRIVING)

    private fun sensor(us: Long, callback: Long, subscription: Long = 1): RotationSample {
        val sample = checkNotNull(RotationSample.fromSensor(values, us * 1000, 0))
        diagnostics.sensor(callback, subscription, us * 1000, sample, armed = true)
        return sample
    }

    private fun snapshot(id: Long, publication: Long, sensor: Long = 0) = PhoneSnapshot(
        publicationId = id, gyro = sensor > 0, producedUs = publication - 1, sensorUs = sensor,
        diagnosticPublicationUs = publication, diagnosticSensorNs = sensor * 1000)

    private fun sent(seq: Long, at: Long, snapshot: PhoneSnapshot, plan: SendPlan = driving) {
        diagnostics.selected(3, at)
        diagnostics.sent(3, seq, at, at + 1, snapshot, plan)
    }

    private fun export(): List<String> {
        diagnostics.stop(1_000_000)
        return StringWriter().also(diagnostics::write).toString().lines()
    }

    @Test fun sensorAndMailboxAccountForTheExactConsumedSample() {
        sensor(2_000, 2_010)
        val consumed = sensor(4_000, 4_020)
        sensor(6_000, 6_030)
        diagnostics.sensor(6_035, 1, 6_000_000, null, true)
        diagnostics.sensor(6_040, 1, 3_000_000, null, true)
        diagnostics.sensor(6_050, 1, 7_000_000, null, true)
        diagnostics.evaluated(consumed, 7_000_000, 17)
        diagnostics.evaluated(consumed, 23_000_000, 18)
        val next = sensor(25_000, 25_010, subscription = 2)
        diagnostics.evaluated(next, 25_020_000, 18)
        val rows = export()
        assertTrue(rows.contains("input_sensor_coverage,7,4,4,1,1,1,2,2010,25010,0,4"))
        assertTrue(rows.contains("input_evaluations,3,2,1,0,1,1"))
        assertTrue(rows.any { it.startsWith("input_metric,main,callback-to-consume,2,0,2980,2990,") })
        assertTrue(rows.any { it.startsWith("input_metric,main,measurement-to-consume,2,0,3000,3020,") })
        assertTrue(rows.any { it.startsWith("input_metric,sensor,measurement-gap,2,0,2000,4000,") })
    }

    @Test fun repeatedTransmissionsAndReevaluationsAreNotNewMeasurements() {
        val first = snapshot(1, 2_000, 1_200)
        val sameMeasurementNewPublication = snapshot(2, 4_000, 1_200)
        val newMeasurement = snapshot(3, 7_000, 6_000)
        diagnostics.publication(PublicationSource.GYRO, 1_990, 2_010, first)
        diagnostics.publication(PublicationSource.FALLBACK, 3_990, 4_010, sameMeasurementNewPublication)
        diagnostics.publication(PublicationSource.GYRO, 6_990, 7_005, newMeasurement)
        diagnostics.publication(PublicationSource.TOUCH, 8_000, 8_005, null)
        diagnostics.fallback(4_000, 81, 80, true)
        diagnostics.fallback(20_000, 97, 96, false)
        sent(1, 3_000, first)
        sent(2, 3_500, first)
        sent(3, 5_000, sameMeasurementNewPublication)
        sent(4, 8_000, newMeasurement)
        sent(5, 9_000, newMeasurement, SendPlan(2, true, false, phase = DrivePhase.RECOVERING))
        sent(6, 10_000, snapshot(4, 9_500))
        sent(7, 11_000, PhoneSnapshot(), SendPlan(2, false, false, phase = DrivePhase.PAUSED, withoutInput = true))
        val rows = export()
        assertTrue(rows.any { it.endsWith(",gyro,armed,4,3,1,0,2,2,0") })
        assertTrue(rows.any { it.endsWith(",gyro,recovering,1,0,1,0,0,1,0") })
        assertTrue(rows.any { it.endsWith(",touch,armed,1,1,0,0,0,0,0") })
        assertTrue(rows.any { it.endsWith(",unknown,paused,1,0,0,1,0,0,0") })
        assertTrue(rows.contains("input_publication_measurements,2,1,0,3"))
        assertTrue(rows.contains("input_publication,TOUCH,1,0"))
        assertTrue(rows.contains("input_fallback,2,1,1,1"))
        assertTrue(rows.any { it.startsWith("input_metric,main,fallback-late,2,0,1000,2000,") })
    }

    @Test fun boundedEvidenceFreezesAndAccountsForASendCutOffAtStop() {
        val p = snapshot(4, 2_000, 1_100)
        val decision = FreshnessDecision(FreshnessReason.GYRO_SAMPLE, 54_001, 54_002, 2, 3, 4, 5, p)
        repeat(20) {
            diagnostics.selected(3, 54_001L + it)
            diagnostics.incident(3, decision, 53_995, it.toLong() + 1, 26)
        }
        val rows = export()
        diagnostics.sent(3, 20, 54_020, 999_999, p, driving)
        sensor(56_000, 56_010)
        diagnostics.boundary(InputBoundary.MODE, 57_000, 1)
        assertEquals(rows, StringWriter().also(diagnostics::write).toString().lines())
        assertTrue(rows.contains("input_capture,1000,1000000,999000"))
        assertTrue(rows.contains("input_sender_coverage,20,0,20"))
        assertTrue(rows.contains("input_tail_coverage,freshness,20,4"))
        assertEquals(16, rows.count { it.startsWith("input_freshness,") })
        assertTrue(rows.first { it.startsWith("input_freshness,") }.startsWith("input_freshness,3,3,54001,54002,2,3,4,5,53995,26,4,1999,1100,2000,"))
    }

    @Test fun aStalledExportDoesNotHoldAProducerLock() {
        diagnostics.stop(10_000)
        val reachedSender = CountDownLatch(1)
        val finishExport = CountDownLatch(1)
        val workers = Executors.newFixedThreadPool(2)
        val writer = object : Writer() {
            override fun write(buffer: CharArray, offset: Int, length: Int) {
                if (String(buffer, offset, length).startsWith("input_sender_coverage")) {
                    reachedSender.countDown()
                    assertTrue(finishExport.await(5, TimeUnit.SECONDS))
                }
            }
            override fun flush() = Unit
            override fun close() = Unit
        }
        try {
            val export = workers.submit { diagnostics.write(writer) }
            assertTrue(reachedSender.await(3, TimeUnit.SECONDS))
            workers.submit { sent(1, 4_000, snapshot(1, 3_000)) }.get(3, TimeUnit.SECONDS)
            finishExport.countDown()
            export.get(3, TimeUnit.SECONDS)
        } finally {
            finishExport.countDown()
            workers.shutdownNow()
        }
    }

    @Test fun filterObservationLeavesSteeringAndClampingUnchanged() {
        val ordinary = GyroSteering()
        val recorded = GyroSteering()
        val observation = GyroFilterObservation()
        val center = RotationSample(Quaternion(0.0, 0.0, 0.0, 1.0), 1_000_000)
        assertTrue(ordinary.center(center, center.timestamp))
        assertTrue(recorded.center(center, center.timestamp))
        val tilted = Quaternion(0.0, 0.0, 0.2, 0.98)
        val times = longArrayOf(2_000_000, 2_500_000, 10_000_000, 70_000_000)
        for ((i, at) in times.withIndex()) {
            val sample = RotationSample(tilted, at)
            assertEquals(ordinary.sample(sample, at), recorded.sample(sample, at, observation), 0f)
            assertTrue(observation.valid)
            assertEquals(intArrayOf(1, 2, 0, 3)[i], observation.timeStep)
            assertTrue(kotlin.math.abs(observation.target) > kotlin.math.abs(observation.output))
        }
    }
}
