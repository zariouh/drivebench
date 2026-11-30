package com.drivebench.controller

import java.util.concurrent.CountDownLatch
import java.util.concurrent.Executors
import java.util.concurrent.TimeUnit
import org.junit.Assert.*
import org.junit.Test

class InputFreshnessDiagnosticsTest {
    private var clock = 0L
    private fun driving(): SessionCoordinator {
        val state = SessionCoordinator(PauseHistory()).apply { freshnessClock = { clock } }
        state.connected()
        state.ack(ControlAck(false,true,true,1,0,"Ready",true), 1_000_000)
        state.sending(1, SendPlan(1,false,false), 1_000_001)
        state.feedback(1, 0, 1_000_002)
        assertTrue(state.activateAt(1_001_000))
        state.ack(ControlAck(true,true,true,2,1,"Driving",true), 1_002_000)
        return state
    }

    private fun snapshot(at: Long, generation: Long = 1, gyro: Boolean = false, sensor: Long = at) =
        PhoneSnapshot(producedUs = at, steeringUs = at, sensorUs = sensor, gyro = gyro,
            enabled = true, armGeneration = generation, recoveryEpoch = 2, publicationId = at / 1000)

    @Test fun normal60HzAndInclusive50MsBoundaryDoNotEmitIncidents() {
        val state = driving()
        for (i in 0..3600) {
            val at = 1_003_000L + i * 16_667L
            clock = at + 1
            val plan = state.plan(snapshot(at - 1_000, gyro = i % 2 == 0), at, at)!!
            assertTrue(plan.armed)
            assertNull(state.senderFreshness)
        }
        val at = 63_000_000L
        clock = at + 300
        assertTrue(state.plan(snapshot(at - 50_000), at, at)!!.armed)
        assertNull(state.senderFreshness)
    }

    @Test fun genuineStaleSnapshotSuspendsAndRecoversUsingOriginalEpochHandshake() {
        val state = driving()
        val diag = InputFreshnessDiagnostics()
        val sender = FreshnessLane(8)
        val p = snapshot(1_003_000)
        clock = 1_067_000
        val plan = state.plan(p, 1_061_000, 1_061_000)!!
        val incident = state.senderFreshness!!
        assertTrue(plan.suspend)
        assertFalse(plan.armed)
        assertFalse(plan.stop)
        assertSame(incident, plan.freshness)
        assertEquals(FreshnessReason.SNAPSHOT_AGE, incident.reason)
        diag.preserve(21, incident, FreshnessRead(1_057_000, 1_060_999, 1_061_000, 500, 2), sender)
        incident.socket = FreshnessSocket(2, 2, 1_067_010, 1_067_050)
        val report = diag.report()
        assertTrue(report.contains("ageAtBasisUs=58000 ageAtDecisionUs=64000"))
        assertTrue(report.contains("readToDecisionUs=6000"))
        assertTrue(report.contains("seq=2 epoch=2 startUs=1067010 returnedUs=1067050"))
        state.ack(ControlAck(false,true,true,3,2,"Recovering",true,recovering = true), 1_070_000)
        val fresh = snapshot(1_071_000).copy(recoveryEpoch = 3)
        val recovery = state.plan(fresh, 1_071_001, 1_071_001)!!
        assertTrue(recovery.armed)
        assertFalse(recovery.suspend)
        state.ack(ControlAck(true,true,true,3,2,"Driving",true,recoveries = 1), 1_072_000)
        assertEquals(DrivePhase.DRIVING, state.view.phase)
        assertNull(state.senderFreshness)
        state.release(PauseCause.DISCONNECT_REQUESTED, 1_075_000)
        assertTrue(state.plan(fresh, 1_076_000, 1_076_000)!!.withoutInput)
        assertFalse(state.activateAt(1_076_500))
        state.close()
        assertEquals(report, diag.report())
    }

    @Test fun lateFallbackDispatchAndSlowInProgressPublicationHaveDistinctTraces() {
        fun capture(enteredUptime: Long, startUs: Long, ended: Boolean): String {
            val diag = InputFreshnessDiagnostics()
            diag.main.mark(FreshnessMark.FALLBACK_QUEUED, 1_004_000, 1020)
            diag.main.mark(FreshnessMark.FALLBACK_ENTER, startUs - 2, 1020, enteredUptime, 0)
            diag.main.mark(FreshnessMark.PUBLISH_START, startUs, 2, 0, 0)
            if (ended) diag.main.mark(FreshnessMark.PUBLISH_END, startUs + 5, 2, 1)
            val state = driving()
            clock = 1_062_000
            state.plan(snapshot(1_003_000), 1_061_000, 1_061_000)
            diag.preserve(22, state.senderFreshness!!, null, FreshnessLane(8))
            return diag.report()
        }
        val late = capture(1059, 1_059_000, true)
        assertTrue(late.contains("FALLBACK_ENTER @1058998 1020 1059 0"))
        assertTrue(late.contains("PUBLISH_END @1059005 2 1"))
        val slow = capture(1020, 1_020_000, false)
        assertTrue(slow.contains("FALLBACK_ENTER @1019998 1020 1020 0"))
        assertTrue(slow.contains("PUBLISH_START @1020000 2 0 0"))
        assertFalse(slow.contains("PUBLISH_END @"))
    }

    @Test fun generationTouchAndGyroFailuresHaveDistinctReasons() {
        val generation = driving()
        clock = 1_052_001
        assertNull(generation.plan(snapshot(1_051_000, generation = 0), 1_052_000, 1_052_000))
        assertNull(generation.senderFreshness)
        assertTrue(generation.plan(snapshot(1_052_000, generation = 0), 1_052_001, 1_052_001)!!.suspend)
        val decision = generation.senderFreshness!!
        assertEquals(FreshnessReason.ARM_GENERATION, decision.reason)
        assertEquals(1L, decision.generation)
        assertEquals(0L, decision.snapshot.armGeneration)
        val touch = driving()
        assertEquals(FreshnessReason.TOUCH_EVENT_AGE, touch.suspendStaleTouch(clock, snapshot(1_050_000))!!.reason)
        assertNull(touch.suspendStaleTouch(clock, snapshot(1_050_000)))
        val gyro = driving()
        assertTrue(gyro.plan(snapshot(1_050_000, gyro = true, sensor = 1_001_000), clock, clock)!!.suspend)
        assertEquals(FreshnessReason.GYRO_SAMPLE, gyro.senderFreshness!!.reason)
    }

    @Test fun publicationMetadataDoesNotChangeAuthenticatedInputOrSuspendBytes() {
        val p = snapshot(1_010_000, gyro = true).copy(controls = Controls(steering = .3f, throttle = .8f))
        val key = ByteArray(32) { 7 }
        for (suspend in listOf(false, true)) {
            val baseline = LanWire.input(5, 42, 2, key, p.copy(publicationId = 0), 1_012_000, !suspend, false, suspend)
            assertArrayEquals(baseline, LanWire.input(5, 42, 2, key, p, 1_012_000, !suspend, false, suspend))
        }
    }

    @Test fun lanesOverwriteAndConcurrentReaderNeverSeesMixedRecords() {
        val lane = FreshnessLane(8)
        val pool = Executors.newSingleThreadExecutor()
        val start = CountDownLatch(1)
        try {
            val writer = pool.submit {
                start.await()
                for (i in 1..100_000L) lane.mark(FreshnessMark.PUBLISH_START, i, i * 2, i * 3)
            }
            start.countDown()
            repeat(20_000) {
                val rows = lane.capture(Long.MAX_VALUE)
                assertTrue(rows.size <= 8)
                assertTrue(rows.zipWithNext().all { (a,b) -> a[1] < b[1] })
                for (row in rows) {
                    assertEquals(row[1] * 2, row[2])
                    assertEquals(row[1] * 3, row[3])
                }
            }
            writer.get(5, TimeUnit.SECONDS)
            assertEquals((99_993L..100_000L).toList(), lane.capture(Long.MAX_VALUE).map { it[1] })
        } finally { pool.shutdownNow() }
    }

    @Test fun firstThreeIncidentsSurviveLaterInputAndAReplacementSession() {
        val diag = InputFreshnessDiagnostics()
        repeat(5) { i ->
            val state = driving()
            clock = 1_061_000L + i
            state.plan(snapshot(1_003_000), clock, clock)
            diag.preserve(100L + i, state.senderFreshness!!, null, FreshnessLane(8))
            state.close()
        }
        repeat(1000) { diag.main.mark(FreshnessMark.PUBLISH_END, 1_062_000L + it, it.toLong(), 1) }
        val report = diag.report()
        assertTrue(report.contains("session=100"))
        assertTrue(report.contains("session=102"))
        assertFalse(report.contains("session=103"))
        assertTrue(report.contains("Additional incidents omitted: 2"))
        assertFalse(report.contains("PUBLISH_END @"))
    }
}
