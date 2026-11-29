package com.drivebench.controller

import org.junit.Assert.*
import org.junit.Test
import java.nio.ByteBuffer
import java.nio.ByteOrder

class OfflinePracticeTest {
    private val idle = LinkView()
    private val key = ByteArray(32) { it.toByte() }

    private fun frame(engine: ControlEngine, view: LinkView, now: Long): PhoneSnapshot? =
        engine.inputForSession(view, now, now, now, focused = true)

    private fun holdTouchControls(engine: ControlEngine) {
        assertTrue(engine.down(1, Role.STEER, 100f, 150f))
        engine.move(1, 138f, 150f)
        assertTrue(engine.down(2, Role.PEDALS, 400f, 150f))
        val targetY = if (engine.throttleDirection == ThrottleDirection.UP) 30f else 270f
        engine.move(2, 400f, targetY)
        assertEquals(Controls(steering = .5f, throttle = 1f), engine.output())
    }

    private fun ready(): SessionCoordinator {
        val session = SessionCoordinator(PauseHistory())
        session.connected()
        session.ack(ControlAck(false, true, true, 1, 0, "Ready", true), 1_000_000)
        return session
    }

    private fun driving(engine: ControlEngine): SessionCoordinator {
        val session = ready()
        frame(engine, session.view, 1_000_000)
        session.sending(1, SendPlan(1, false, false), 1_000_000)
        session.feedback(1, 0, 1_000_000)
        assertTrue(session.arm(false, true, 1_001_000))
        engine.setPaused(false)
        session.ack(ControlAck(true, true, true, 2, 1, "Driving", true), 1_002_000)
        frame(engine, session.view, 1_003_000)
        return session
    }

    private fun packetAxes(snapshot: PhoneSnapshot, plan: SendPlan, now: Long): List<Int> {
        val bytes = LanWire.input(1, 1, plan.epoch, key, snapshot, now,
            plan.armed, plan.stop, plan.suspend)
        assertTrue(LanWire.authentic(bytes, 72, key))
        val data = ByteBuffer.wrap(bytes).order(ByteOrder.LITTLE_ENDIAN)
        return listOf(data.getShort(48).toInt(), data.getShort(56).toInt() and 65535,
            data.getShort(58).toInt() and 65535)
    }

    @Test fun coldStartCanDriveTheLocalReadoutWithoutCreatingSenderInput() {
        val engine = ControlEngine()
        val session = SessionCoordinator(PauseHistory())
        assertTrue(idle.offlinePractice)
        assertNull(frame(engine, idle, 1_000_000))
        assertFalse(engine.paused)
        holdTouchControls(engine)
        val contact = engine.contacts.last()
        repeat(100) {
            assertNull(frame(engine, idle, 1_001_000L + it * 16_000))
            assertNull(session.plan(PhoneSnapshot(), 1_001_000L + it * 16_000, 0))
            assertSame(contact, engine.contacts.last())
        }
        val render = ControlRenderState.capture(engine, false, 800, 400)
        assertFalse(render.paused)
        assertEquals(Controls(steering = .5f, throttle = 1f), render.controls)
        val ui = ConnectionPolicy.present(idle, engine.paused, false)
        assertEquals(ConnectionPolicy.Badge.OFFLINE, ui.badge)
        assertEquals(ConnectionPolicy.PRACTICE_NOTICE, ui.message)
        assertFalse(ui.enabled)
    }

    @Test fun bothThrottleDirectionsAndNeutralNotchesWorkDuringPractice() {
        for (direction in ThrottleDirection.entries) {
            val engine = ControlEngine()
            engine.throttleDirection = direction
            assertNull(frame(engine, idle, 1_000_000))
            holdTouchControls(engine)
            val pedal = engine.contacts.last()
            var pulses = 0
            val haptics = NeutralPedalHaptics({ pulses++ }, {})
            haptics.position(engine, engine.output(), true, 1000)
            repeat(20) { cycle ->
                val time = 1100L + cycle * 400
                engine.move(2, 365f, pedal.y)
                assertNull(frame(engine, idle, time * 1000))
                haptics.position(engine, engine.output(), true, time)
                assertEquals(Controls(steering = .5f), engine.output())
                engine.move(2, 280f, pedal.y)
                haptics.position(engine, engine.output(), true, time + 100)
                assertEquals(Controls(steering = .5f, brake = 1f), engine.output())
                engine.move(2, 365f, pedal.y)
                haptics.position(engine, engine.output(), true, time + 200)
                engine.move(2, 400f, pedal.y)
                haptics.position(engine, engine.output(), true, time + 300)
                assertEquals(Controls(steering = .5f, throttle = 1f), engine.output())
                assertSame(pedal, engine.contacts.last())
            }
            assertEquals(40, pulses)
        }
    }

    @Test fun gyroCalibrationAndSamplesDriveLocalSteeringWithoutSessionAuthority() {
        val engine = ControlEngine()
        val gyro = GyroSteering()
        engine.setMode(DrivingMode.GYRO)
        assertNull(frame(engine, idle, 1_000_000))
        val center = RotationSample(Quaternion(0.0, 0.0, 0.0, 1.0), 1_000_000_000)
        assertTrue(gyro.center(center, center.timestamp))
        val tilted = RotationSample(Quaternion(0.0, 0.0, .25, .9682458), 1_016_000_000)
        engine.gyroSteering = gyro.sample(tilted, tilted.timestamp)
        engine.gyroReady = gyro.calibrated
        assertNull(frame(engine, idle, 1_016_000))
        assertTrue(engine.output().steering < 0f)
        assertFalse(engine.paused)
    }

    @Test fun inProgressPairingReleasesPracticeTouchesWithoutPublishing() {
        val stages = mapOf(
            LinkStage.FINDING_WIFI to ConnectionPolicy.Badge.CONNECTING,
            LinkStage.CONNECTING to ConnectionPolicy.Badge.CONNECTING,
            LinkStage.SECURING to ConnectionPolicy.Badge.VERIFYING,
            LinkStage.APPROVAL to ConnectionPolicy.Badge.AWAITING_PC
        )
        for ((stage, badge) in stages) {
            val engine = ControlEngine()
            frame(engine, idle, 1_000_000)
            holdTouchControls(engine)
            val pending = LinkView(stage = stage)
            assertFalse(pending.offlinePractice)
            assertNull(frame(engine, pending, 1_016_000))
            assertTrue(engine.paused)
            assertTrue(engine.contacts.isEmpty())
            assertEquals(Controls(), engine.output())
            assertEquals(badge, ConnectionPolicy.present(pending, true, false).badge)
        }
    }

    @Test fun heldPracticeAndPreGrantTouchesCannotBecomeLivePacketValues() {
        val engine = ControlEngine()
        frame(engine, idle, 900_000)
        holdTouchControls(engine)
        engine.move(2, 280f, 30f)
        assertEquals(1f, engine.output().brake, 0f)

        val session = ready()
        val baseline = requireNotNull(frame(engine, session.view, 1_000_000))
        assertEquals(Controls(), baseline.controls)
        assertFalse(baseline.enabled)
        assertFalse(session.arm(false, true, 1_000_000))
        val neutralPlan = requireNotNull(session.plan(baseline, 1_000_000, 1_000_000))
        assertEquals(listOf(0, 0, 0), packetAxes(baseline, neutralPlan, 1_000_000))
        assertTrue(session.sending(1, neutralPlan, 1_000_000))
        session.feedback(1, 0, 1_000_000)
        assertTrue(session.arm(false, true, 1_001_000))
        engine.setPaused(false)
        engine.move(1, 200f, 150f)
        engine.move(2, 400f, 30f)
        assertEquals(Controls(), engine.output())

        holdTouchControls(engine)
        val waiting = requireNotNull(frame(engine, session.view, 1_002_000))
        val pendingPlan = requireNotNull(session.plan(waiting, 1_002_000, 1_002_000))
        assertEquals(listOf(0, 0, 0), packetAxes(waiting, pendingPlan, 1_002_000))
        session.ack(ControlAck(true, true, true, 2, 1, "Driving", true), 1_003_000)
        val granted = requireNotNull(frame(engine, session.view, 1_004_000))
        val grantedPlan = requireNotNull(session.plan(granted, 1_004_000, 1_004_000))
        assertEquals(listOf(0, 0, 0), packetAxes(granted, grantedPlan, 1_004_000))
        assertTrue(engine.contacts.isEmpty())

        holdTouchControls(engine)
        val live = requireNotNull(frame(engine, session.view, 1_020_000))
        assertEquals(listOf(16384, 0, 65535), packetAxes(live,
            requireNotNull(session.plan(live, 1_020_000, 1_020_000)), 1_020_000))
    }

    @Test fun stopAcknowledgementAndTerminalLinkStatePrecedePractice() {
        val engine = ControlEngine()
        val session = driving(engine)
        holdTouchControls(engine)
        session.stop(PauseCause.CONNECTION_MENU, 1_010_000)
        assertFalse(session.view.offlinePractice)
        val stopping = requireNotNull(frame(engine, session.view, 1_011_000))
        val stop = requireNotNull(session.plan(stopping, 1_011_000, 1_011_000))
        assertTrue(stop.stop)
        assertEquals(listOf(0, 0, 0), packetAxes(stopping, stop, 1_011_000))
        assertFalse(session.view.releaseConfirmed)
        session.ack(ControlAck(false, true, true, 3, 2, "Stopped", true), 1_012_000)
        assertTrue(session.view.releaseConfirmed)
        assertFalse(session.view.offlinePractice)
        session.close()
        assertFalse(session.view.offlinePractice)
        assertNull(frame(engine, session.view, 1_013_000))
        assertTrue(engine.paused)
        assertNull(frame(engine, idle, 1_014_000))
        assertFalse(engine.paused)
        assertEquals(Controls(), engine.output())
        holdTouchControls(engine)
    }

    @Test fun disconnectStopUsesTheExistingAcknowledgementDeadline() {
        val engine = ControlEngine()
        val session = driving(engine)
        session.stop(PauseCause.CONNECTION_MENU, 1_010_000)
        val atDeadline = requireNotNull(frame(engine, session.view, 3_010_000))
        assertNull(session.plan(atDeadline, 3_010_000, 0)?.disconnect)
        assertNotNull(session.plan(atDeadline, 3_010_001, 0)?.disconnect)
        assertFalse(session.view.offlinePractice)
    }

    @Test fun abruptLossClearsHeldContactsBeforeReturningToPractice() {
        val engine = ControlEngine()
        val session = driving(engine)
        holdTouchControls(engine)
        session.close()
        val failed = LinkView(stage = LinkStage.FAILED, reason = "Wi-Fi changed")
        // The UI can see the terminal state without an intervening close-state frame.
        assertNull(frame(engine, failed, 1_020_000))
        assertTrue(engine.contacts.isEmpty())
        assertFalse(engine.paused)
        engine.move(2, 400f, 30f)
        assertEquals(Controls(), engine.output())
        holdTouchControls(engine)
    }

    @Test fun lossDuringArmPendingAlsoRetiresZeroGenerationContacts() {
        val engine = ControlEngine()
        val session = ready()
        frame(engine, session.view, 1_000_000)
        session.sending(1, SendPlan(1, false, false), 1_000_000)
        session.feedback(1, 0, 1_000_000)
        assertTrue(session.arm(false, true, 1_001_000))
        engine.setPaused(false)
        frame(engine, session.view, 1_002_000)
        holdTouchControls(engine)
        assertEquals(0L, session.view.armGeneration)
        session.close()
        assertNull(frame(engine, idle, 1_003_000))
        assertTrue(engine.contacts.isEmpty())
        assertFalse(engine.paused)
    }

    @Test fun recoveryRetainsLiveContactAndUsesTheOriginalFreshEpochGuard() {
        val engine = ControlEngine()
        val session = driving(engine)
        holdTouchControls(engine)
        val contact = engine.contacts.last()
        val old = requireNotNull(frame(engine, session.view, 1_010_000))
        session.ack(ControlAck(false, true, true, 3, 1, "Recovering", true, true), 1_011_000)
        val recovering = session.view
        assertFalse(recovering.offlinePractice)
        for (feedbackFresh in listOf(true, false)) {
            val ui = ConnectionPolicy.present(recovering, false, feedbackFresh)
            assertEquals(ConnectionPolicy.Badge.RECOVERING, ui.badge)
            assertTrue(ui.enabled)
        }
        val oldPlan = requireNotNull(session.plan(old, 1_012_000, 1_012_000))
        assertTrue(oldPlan.suspend)
        assertFalse(oldPlan.armed)
        val fresh = requireNotNull(frame(engine, recovering, 1_026_000))
        assertSame(contact, engine.contacts.last())
        assertTrue(session.plan(fresh, 1_027_000, 1_027_000)!!.armed)
        session.ack(ControlAck(true, true, true, 3, 1, "Driving", true, recoveries = 1), 1_028_000)
        assertEquals(ConnectionPolicy.Badge.CONNECTED, ConnectionPolicy.present(session.view, false, true).badge)
        assertEquals(fresh.controls, frame(engine, session.view, 1_029_000)!!.controls)
        assertSame(contact, engine.contacts.last())
    }

    @Test fun connectedManualPauseKeepsTheControllerPausedUntilResume() {
        val engine = ControlEngine()
        val session = driving(engine)
        holdTouchControls(engine)
        session.stop(PauseCause.STOP_BUTTON, 1_010_000)
        frame(engine, session.view, 1_011_000)
        session.ack(ControlAck(false, true, true, 3, 2, "Stopped", true), 1_012_000)
        repeat(20) {
            val paused = requireNotNull(frame(engine, session.view, 1_013_000L + it * 16_000))
            assertEquals(DisabledReason.ENGINE_PAUSED, paused.disabledReason)
            assertEquals(Controls(), paused.controls)
            assertTrue(engine.paused)
            assertFalse(session.view.offlinePractice)
        }
    }

    @Test fun practiceCancelAndForegroundReturnNeedFreshTouches() {
        val engine = ControlEngine()
        val dispatcher = TouchInputDispatcher(engine) { _, _ -> Role.PEDALS }
        frame(engine, idle, 1_000_000)
        val start = listOf(TouchPointer(2, 400f, 150f))
        val held = listOf(TouchPointer(2, 400f, 30f))
        dispatcher.dispatch(TouchAction.DOWN, 0, start)
        dispatcher.dispatch(TouchAction.MOVE, 0, held)
        assertEquals(1f, engine.output().throttle, 0f)
        dispatcher.dispatch(TouchAction.CANCEL, 0, held)
        assertNull(frame(engine, idle, 1_016_000))
        assertFalse(engine.paused)
        assertEquals(Controls(), engine.output())
        dispatcher.dispatch(TouchAction.DOWN, 0, start)
        dispatcher.dispatch(TouchAction.MOVE, 0, held)
        engine.setPaused(true) // The existing background path.
        assertTrue(engine.contacts.isEmpty())
        assertNull(frame(engine, idle, 1_032_000)) // The resumed input owner.
        dispatcher.dispatch(TouchAction.MOVE, 0, held)
        assertEquals(Controls(), engine.output())
        assertTrue(dispatcher.dispatch(TouchAction.DOWN, 0, start))
    }

    @Test fun localSensitivityAndDirectionSettingsApplyWithoutAConnection() {
        val engine = ControlEngine()
        frame(engine, idle, 1_000_000)
        engine.travel = 100f
        engine.pedalSettings = AdaptivePedalSettings(travelDp = 70f)
        engine.throttleDirection = ThrottleDirection.DOWN
        engine.down(1, Role.STEER, 100f, 150f)
        engine.move(1, 150f, 150f)
        engine.down(2, Role.PEDALS, 400f, 150f)
        engine.move(2, 400f, 220f)
        assertNull(frame(engine, idle, 1_016_000))
        assertEquals(Controls(steering = .5f, throttle = 1f), engine.output())
    }

    @Test fun establishedPublicationKeepsTouchSensorAndFocusEvidence() {
        val engine = ControlEngine()
        val session = driving(engine)
        val touch = engine.inputForSession(session.view, 1_030_000, 1_019_000, 1_028_000, false)!!
        assertEquals(1_030_000L, touch.producedUs)
        assertEquals(1_019_000L, touch.steeringUs)
        assertEquals(1_028_000L, touch.sensorUs)
        assertEquals(session.view.epoch, touch.recoveryEpoch)
        assertEquals(session.view.armGeneration, touch.armGeneration)
        assertEquals(DisabledReason.WINDOW_FOCUS, touch.disabledReason)
        engine.setMode(DrivingMode.GYRO)
        val gyro = engine.inputForSession(session.view, 1_030_000, 1_019_000, 1_028_000, true)!!
        assertEquals(1_028_000L, gyro.steeringUs)
        assertEquals(DisabledReason.GYRO_UNCALIBRATED, gyro.disabledReason)
        assertFalse(gyro.enabled)
    }
}
