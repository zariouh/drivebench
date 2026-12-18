package com.drivebench.controller

import org.junit.Assert.*
import org.junit.Test
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit

class InputPublicationTest {
    @Test fun renderSnapshotDoesNotShareMutableContactsOrTouchEngineAfterPublication() {
        val engine=ControlEngine();engine.down(1,Role.PEDALS,100f,100f);engine.move(1,100f,10f)
        val published=ControlRenderState.capture(engine,false,800,400)
        engine.move(1,50f,100f);engine.up(1)
        assertEquals(10f,published.contacts.single().y,0f)
        assertTrue(published.controls.throttle>0);assertEquals(0f,engine.output().throttle,0f)
    }
    @Test fun blockedRendererDoesNotOwnControlPublicationOrEngineLock() {
        val started=CountDownLatch(1);val release=CountDownLatch(1)
        val engine=ControlEngine();val render=ControlRenderState.capture(engine,false,800,400)
        val thread=Thread { started.countDown();release.await();assertEquals(0f,render.controls.throttle,0f) }
        thread.start();assertTrue(started.await(1,TimeUnit.SECONDS))
        try {
            engine.down(1,Role.PEDALS,100f,100f);engine.move(1,100f,0f)
            repeat(100) { assertTrue(ControlRenderState.capture(engine,false,800,400).controls.throttle>0) }
        } finally { release.countDown();thread.join(1000) }
    }
    @Test fun delayedAndFutureTouchEventsCannotBeRestampedWithDispatchTime() {
        assertEquals(899_000L,InputEventTime.elapsedUs(980,1000,920_000))
        assertNull(InputEventTime.elapsedUs(940,1000,920_000))
        assertNull(InputEventTime.elapsedUs(1001,1000,920_000))
    }
    @Test fun recentEventReplacesAnOtherwiseRedundantFallback() {
        val cadence = InputPublicationCadence()
        assertEquals(0L, cadence.fallbackDelayMs(100))
        cadence.published(100)
        cadence.published(112)
        assertEquals(12L, cadence.fallbackDelayMs(116))
        assertEquals(0L, cadence.fallbackDelayMs(128))
    }

    @Test fun heldInputStillGetsPeriodicPublicationAfterEventsStop() {
        val cadence = InputPublicationCadence()
        val progress = InputDispatchProgress()
        assertTrue(progress.position(100, 104, 1_000_000))
        cadence.published(104)
        assertEquals(995_000L, progress.sourceForPublication(1_000_000))
        assertEquals(0L, cadence.fallbackDelayMs(120))
        assertEquals(1_016_000L, progress.sourceForPublication(1_016_000))
        cadence.published(120)
        assertEquals(16L, cadence.fallbackDelayMs(120))
        cadence.reset()
        assertEquals(0L, cadence.fallbackDelayMs(121))
    }

    @Test fun rateChangesRecomputeOneDeadlineAndNeverRepayMissedSlots() {
        assertEquals(listOf(16L, 11L, 8L, 7L, 6L, 5L, 4L, 2L), UdpRate.entries.map {
            InputPublicationCadence().apply { useRate(it) }.intervalMs
        })
        val cadence = InputPublicationCadence()
        cadence.published(100)
        assertEquals(12L, cadence.fallbackDelayMs(104))
        cadence.useRate(UdpRate.EXPERIMENT_90)
        assertEquals(7L, cadence.fallbackDelayMs(104))
        cadence.useRate(UdpRate.EXPERIMENT_120)
        assertEquals(4L, cadence.fallbackDelayMs(104))
        cadence.published(106) // A real touch or gyro callback supersedes the queued deadline.
        assertEquals(6L, cadence.fallbackDelayMs(108))
        assertEquals(0L, cadence.fallbackDelayMs(900))
        cadence.published(900)
        assertEquals(8L, cadence.fallbackDelayMs(900))
        cadence.useRate(UdpRate.BASELINE)
        assertEquals(16L, cadence.fallbackDelayMs(900))
    }

    @Test fun fasterFallbackCannotReevaluateHeldGyroEarlyOrRenewSensorFreshness() {
        val p = RotationSample(Quaternion(0.0, 0.0, 0.0, 1.0), 1_000_000_000)
        val next = RotationSample(p.rotation, p.timestamp + 8_000_000)
        val first = p.timestamp
        assertFalse(gyroEvaluationDue(p, p, first + 8_000_000, first))
        assertFalse(gyroEvaluationDue(p, p, first + 15_999_999, first))
        assertTrue(gyroEvaluationDue(p, p, first + 16_000_000, first))
        assertTrue(gyroEvaluationDue(next, p, next.timestamp, first))

        val engine = ControlEngine().apply { setMode(DrivingMode.GYRO); gyroReady = true; setPaused(false) }
        val connection = LinkView(connected = true, armed = true, phase = DrivePhase.DRIVING)
        val sensorUs = first / 1000
        val fallback = engine.inputForSession(connection, sensorUs + 51_000, 0, sensorUs, true)!!
        assertEquals(sensorUs, fallback.sensorUs)
        assertEquals(PauseCause.GYRO_DELAY, SenderHealth.interruption(fallback, fallback.producedUs, fallback.producedUs))
    }

    @Test fun actualInputOwnerStallRemainsStaleEvenWhileRendererAndNetworkRun() {
        val p=PhoneSnapshot(Controls(throttle=1f),1_000_000,1_000_000,1_000_000,false,true)
        assertEquals(PauseCause.UI_DELAY,SenderHealth.interruption(p,1_055_000,1_055_000))
        val bytes=LanWire.input(7,1,2,ByteArray(32),p,1_055_000,false,false,true)
        val b=java.nio.ByteBuffer.wrap(bytes).order(java.nio.ByteOrder.LITTLE_ENDIAN)
        assertEquals(1_000_000,b.getLong(32));assertEquals(55_000,b.getInt(64))
        assertEquals(0,b.getShort(58).toInt());assertTrue(b.getShort(6).toInt() and 32!=0)
    }
    @Test fun genuineInputCyclePreservesNewMotionSourceAndDoesNotReclassifyAnOldQueuedMove() {
        val progress=InputDispatchProgress()
        assertTrue(progress.position(980,1000,920_000))
        assertEquals(899_000L,progress.sourceForPublication(921_000))
        assertFalse(progress.position(940,1000,922_000))
        // Stationary held contacts can be validated only by another real input-owner cycle.
        assertEquals(923_000L,progress.sourceForPublication(923_000))
    }

}
