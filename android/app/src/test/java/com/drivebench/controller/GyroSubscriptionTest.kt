package com.drivebench.controller

import org.junit.Assert.*
import org.junit.Test

class GyroSubscriptionTest {
    private val neutral = floatArrayOf(0f, 0f, 0f, 1f)

    @Test fun requestTracksUdpRateAndRespectsTheReportedMinimumDelay() {
        assertEquals(listOf(16_667, 11_111, 8_333), UdpRate.entries.map { it.gyroRequestUs(5_000) })
        assertEquals(listOf(16_667, 12_000, 12_000), UdpRate.entries.map { it.gyroRequestUs(12_000) })
        assertEquals(8_333, UdpRate.EXPERIMENT_120.gyroRequestUs(0))
    }

    @Test fun duplicateOrReorderedCallbacksCannotCreateNewSamplesOrRefreshTheirTimestamps() {
        val mailbox = GyroSampleMailbox()
        val latest = mailbox.receive(neutral, 10_000) {}
        assertNotNull(latest)
        assertNull(mailbox.receive(neutral, 10_000) {})
        assertNull(mailbox.receive(neutral, 9_000) {})
        assertSame(latest, mailbox.latest)
        assertNull(mailbox.receive(floatArrayOf(0f, Float.NaN, 0f), 12_000) {})
        assertNull(mailbox.latest)
        assertNull(mailbox.receive(neutral, 10_000) {})
        assertEquals(13_000L, mailbox.receive(neutral, 13_000) {}!!.timestamp)
    }

    @Test fun aRetiredSubscriptionCannotDeliverAnInFlightOrLateCallback() {
        val old = GyroSampleMailbox()
        val current = GyroSampleMailbox()
        assertNull(old.receive(neutral, 10_000) { old.retire() })
        assertNull(old.receive(neutral, 20_000) { fail("retired callback reached observer") })
        assertNull(old.latest)
        assertSame(current.receive(neutral, 30_000) {}, current.latest)
    }

    @Test fun subscriptionResetRequiresExplicitCalibrationBeforeFreshNeutralProof() {
        val gyro = GyroSteering()
        val engine = ControlEngine().apply { setMode(DrivingMode.GYRO) }
        val q = Quaternion(0.0, 0.0, 0.0, 1.0)
        val center = RotationSample(q, 100_000_000)
        assertTrue(gyro.center(center, center.timestamp))
        val generation = gyro.calibrationGeneration
        gyro.reset(GyroCalibrationReason.SENSOR_SUBSCRIPTION)
        assertEquals(generation + 1, gyro.calibrationGeneration)
        val next = RotationSample(q, 200_000_000)
        val now = next.timestamp / 1_000
        val view = LinkView(connected = true, epoch = 4, phase = DrivePhase.RECOVERING)
        engine.gyroSteering = gyro.sample(next, next.timestamp)
        engine.gyroReady = gyro.calibrated
        val disabled = engine.inputForSession(view, now, 0, now, true, gyroPoseNeutral = gyro.measuredNeutral)!!
        assertEquals(PauseCause.GYRO_DELAY, SenderHealth.interruption(disabled, now, now))
        assertEquals(ResumeBlock.GYRO_NOT_READY, disabled.activationInputBlock(now, 4))

        assertTrue(gyro.center(next, next.timestamp))
        engine.gyroSteering = gyro.sample(next, next.timestamp)
        engine.gyroReady = gyro.calibrated
        val fresh = engine.inputForSession(view, now, 0, now, true, gyroPoseNeutral = gyro.measuredNeutral)!!
        assertEquals(ResumeBlock.NONE, fresh.activationInputBlock(now, 4))
        assertEquals(ResumeBlock.GYRO_SAMPLE_STALE, fresh.activationInputBlock(now + 50_001, 4))
    }
}
