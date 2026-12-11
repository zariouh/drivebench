package com.drivebench.controller

import org.junit.Assert.*
import org.junit.Test

class PostureReacquisitionTest {
    private val start = 1_000_000L
    private val raised = start + 10_000_000L
    private fun paused(s: SessionCoordinator, at: Long, centered: Boolean = false) =
        PhoneSnapshot(producedUs = at, steeringUs = at, sensorUs = at, gyro = true, sensorReady = true,
            armGeneration = s.view.armGeneration, disabledReason = DisabledReason.ENGINE_PAUSED,
            recoveryEpoch = s.view.epoch, gyroPoseNeutral = centered, gyroAngle = if (centered) 0.0 else 20.0)
    private fun echo(s: SessionCoordinator, p: SendPlan, sequence: Long, at: Long) {
        assertTrue(s.sending(sequence, p, at))
        s.feedback(sequence, 0, at + 1, inputSentUs = at)
    }
    private fun driving(supported: Boolean = true): SessionCoordinator {
        val s = SessionCoordinator(PauseHistory())
        s.connected(start, supported)
        s.ack(ControlAck(false, true, true, 1, 0, "Ready", true), start + 1)
        val tilted = paused(s, start + 2)
        assertFalse(s.plan(tilted, start + 2, 0)!!.physicalNeutralEligible)
        assertEquals("none", s.command().name)
        val neutral = paused(s, start + 3, centered = true)
        echo(s, s.plan(neutral, start + 3, 0)!!, 1, start + 3)
        s.plan(neutral, start + 5, 0)
        assertEquals("arm", s.command().name)
        s.ack(ControlAck(true, true, true, 2, 1, "Driving", true), start + 6)
        return s
    }
    private fun flat(s: SessionCoordinator) {
        s.suspendGyroPosture(start + 7)
        assertTrue(s.plan(PhoneSnapshot(), start + 8, 0)!!.withoutInput)
    }

    @Test fun suspendedSessionCanRestoreWithFreshTiltAfterALongFlatPeriod() {
        for (angle in listOf(-20.0, 0.0, 20.0)) {
            val s = driving()
            flat(s)
            assertEquals("posture-stop", s.command().name)
            s.ack(ControlAck(false, true, true, 3, 2, "Flat", true, postureSuspended = true), start + 9)
            assertNull(s.plan(PhoneSnapshot(), raised, 0)!!.disconnect)
            assertFalse(s.canTapGameButton())
            val p = paused(s, raised + 1).copy(gyroAngle = angle, gyroPoseNeutral = angle == 0.0)
            val plan = s.plan(p, raised + 1, 0)!!
            assertTrue(plan.postureProof)
            assertFalse(plan.physicalNeutralEligible)
            assertFalse(plan.armed)
            echo(s, plan, 2, raised + 1)
            assertFalse(s.view.neutralConfirmed)
            s.plan(p, raised + 3, 0)
            assertEquals("posture-arm", s.command().name)
            s.ack(ControlAck(true, true, true, 4, 3, "Driving", true), raised + 4, p)
            assertTrue(s.view.postureGrant)
            val engine = ControlEngine().apply {
                setMode(DrivingMode.GYRO); setPaused(true); gyroReady = true; gyroSteering = (angle/40).toFloat()
            }
            assertFalse(engine.down(1, Role.THROTTLE, 0f, 80f))
            val first = engine.inputForSession(s.view, raised + 5, 0, raised + 1, true)!!
            assertEquals((angle/40).toFloat(), first.controls.steering, 0.0001f)
            engine.move(1, 0f, 0f)
            assertEquals(0f, engine.output().throttle, 0f)
            assertTrue(engine.down(2, Role.THROTTLE, 0f, 80f))
            engine.move(2, 0f, 0f)
            assertTrue(engine.output().throttle > 0f)
        }
    }

    @Test fun fallbackAndInvalidationsKeepTheOrdinaryContract() {
        val old = driving(false)
        flat(old)
        assertEquals("stop", old.command().name)
        old.ack(ControlAck(false, true, true, 3, 2, "Stopped", true), start + 9)
        assertFalse(old.plan(paused(old, raised), raised, 0)!!.postureProof)
        for (cancel in listOf(PauseCause.CENTER_CHANGED, PauseCause.MODE_CHANGED, PauseCause.GYRO_MEASUREMENT_INVALID,
            PauseCause.GYRO_DISPLAY_ROTATION, PauseCause.GYRO_SUBSCRIPTION_RESTART, PauseCause.APP_BACKGROUND)) {
            val s = driving()
            flat(s)
            s.ack(ControlAck(false, true, true, 3, 2, "Flat", true, postureSuspended = true), start + 9)
            s.release(cancel, raised)
            assertEquals("stop", s.command().name)
            assertFalse(s.view.posturePending)
            assertTrue(s.plan(paused(s, raised + 1), raised + 1, 0)!!.withoutInput)
        }
    }

    @Test fun flatteningAgainReleasesBeforeDelayedGrantCanBecomeActive() {
        val s = driving()
        flat(s)
        s.ack(ControlAck(false, true, true, 3, 2, "Flat", true, postureSuspended = true), start + 9)
        assertFalse(s.plan(paused(s, raised - 51_000), raised, 0)!!.postureProof)
        val p = paused(s, raised)
        echo(s, s.plan(p, raised + 1, 0)!!, 2, raised + 1)
        s.plan(p, raised + 3, 0)
        assertEquals("posture-arm", s.command().name)
        s.suspendGyroPosture(raised + 4)
        s.ack(ControlAck(true, true, true, 4, 3, "Driving", true), raised + 5, p)
        assertEquals("stop", s.command().name)
        assertFalse(s.plan(p, raised + 6, 0)!!.armed)
        s.ack(ControlAck(false, true, true, 5, 4, "Stopped", true), raised + 7)
        assertFalse(s.view.posturePending)
    }
}
