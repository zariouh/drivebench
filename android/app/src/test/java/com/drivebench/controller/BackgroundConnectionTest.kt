package com.drivebench.controller

import org.junit.Assert.*
import org.junit.Test

class BackgroundConnectionTest {
    private class Rig {
        val state = SessionCoordinator(PauseHistory())
        val engine = ControlEngine()
        val touch = TouchInputDispatcher(engine) { _, _ -> Role.PEDALS }
        var sequence = 0L

        fun ack(at: Long, epoch: Long, command: Long = state.command().id, armed: Boolean = false,
                recovering: Boolean = false, sync: Boolean = true) {
            state.ack(ControlAck(armed, true, sync, epoch, command, "Receiver state", true, recovering), at)
        }

        fun snapshot(at: Long, controls: Controls = Controls()) =
            PhoneSnapshot(controls, at, at, 0L, false, false, state.view.armGeneration, true,
                DisabledReason.ENGINE_PAUSED, state.view.epoch)

        fun input(at: Long, snapshot: PhoneSnapshot = snapshot(at)): SendPlan {
            val plan = checkNotNull(state.plan(snapshot, at, state.lastFeedbackUs))
            assertTrue(state.sending(++sequence, plan, at))
            return plan
        }

        fun neutralEcho(at: Long) {
            val plan = input(at)
            assertFalse(plan.armed || plan.stop || plan.suspend || plan.withoutInput)
            state.feedback(sequence, 0, at + 1, sequence)
        }

        fun connect() {
            state.connected(1_000_000)
            ack(1_000_001, 1)
        }

        fun drive() {
            connect()
            neutralEcho(1_001_000)
            assertTrue(state.arm(false, 1_002_000, 1))
            ack(1_003_000, 2, armed = true)
        }

        fun pause() {
            state.setInteractive(false, 1_004_000)
            assertEquals("stop", state.command().name)
            assertEquals(2L, state.command().id)
        }
    }

    @Test fun pairingAndConnectedIdleContinueControlExchangeInBackground() {
        val r = Rig()
        r.state.setInteractive(false, 999_000)
        r.connect()
        assertTrue(r.state.view.connected)
        assertEquals(LinkCommand(), r.state.command())
        for (at in listOf(1_003_000L, 1_103_000L, 6_000_000L)) {
            r.ack(at, 1)
            val packet = r.input(at + 1)
            assertTrue(packet.withoutInput)
            assertFalse(packet.armed || packet.stop || packet.suspend)
        }
        r.state.setInteractive(true, 6_001_000)
        r.neutralEcho(6_002_000)
        r.input(6_003_000)
        assertEquals(LinkCommand(), r.state.command())
        assertEquals(DrivePhase.PAUSED, r.state.view.phase)
    }

    @Test fun backgroundStopUsesTlsAndForegroundRequiresNewNeutralProofAndOneResume() {
        val r = Rig()
        r.drive()
        r.pause()
        val prior = r.snapshot(1_003_500, Controls(1f, 1f, 1f))
        val duringStop = r.input(1_005_000, prior)
        assertTrue(duringStop.withoutInput)
        assertFalse(duringStop.armed || duringStop.stop)
        r.ack(1_006_000, 3)
        assertTrue(r.state.view.connected)
        val background = r.input(5_000_000)
        assertTrue(background.withoutInput)
        r.state.feedback(r.sequence, 0, 5_000_001)
        assertFalse(r.state.view.neutralConfirmed)

        r.state.setInteractive(true, 5_001_000)
        repeat(4) { r.state.setInteractive(true, 5_001_000L + it) }
        r.input(5_002_000, prior)
        assertEquals(2L, r.state.command().id)
        r.neutralEcho(5_003_000)
        val pending = r.input(5_004_000)
        assertFalse(pending.armed)
        assertEquals(LinkCommand(3, "arm"), r.state.command())
        repeat(3) { r.input(5_005_000L + it) }
        assertEquals(3L, r.state.command().id)
        r.ack(5_006_000, 4, armed = true)
        assertEquals(DrivePhase.DRIVING, r.state.view.phase)
    }

    @Test fun focusScreenAndActivityChangesDuringStopAndArmKeepOneTransport() {
        val r = Rig()
        r.drive()
        r.pause()
        r.state.setInteractive(true, 1_005_000)
        r.state.setInteractive(false, 1_006_000)
        r.state.setInteractive(true, 1_007_000)
        assertEquals(LinkCommand(2, "stop"), r.state.command())
        r.ack(1_008_000, 3)
        r.neutralEcho(1_009_000)
        r.input(1_010_000)
        assertEquals(LinkCommand(3, "arm"), r.state.command())
        r.state.setInteractive(false, 1_011_000)
        assertTrue(r.input(1_012_000).withoutInput)
        r.ack(1_013_000, 4, armed = true)
        assertEquals(LinkCommand(4, "stop"), r.state.command())
        r.ack(1_014_000, 5)
        r.state.setInteractive(true, 1_015_000)
        r.neutralEcho(1_016_000)
        r.input(1_017_000)
        assertEquals(LinkCommand(5, "arm"), r.state.command())
        assertTrue(r.state.view.connected)
    }

    @Test fun userStopAndReceiverFaultNeverRestoreAutomatically() {
        for (fault in listOf("explicit stop", "intervening receiver fault", "later receiver fault", "unsynced stop")) {
            val r = Rig()
            r.drive()
            r.pause()
            when (fault) {
                "explicit stop" -> {
                    r.state.stop(PauseCause.STOP_BUTTON, 1_005_000)
                    assertTrue(r.input(1_005_001).stop)
                    r.ack(1_006_000, 3)
                }
                "intervening receiver fault" -> r.ack(1_006_000, 4)
                "later receiver fault" -> { r.ack(1_006_000, 3); r.ack(1_007_000, 4) }
                else -> { r.ack(1_006_000, 3, sync = false); r.ack(1_007_000, 3) }
            }
            r.state.setInteractive(true, 1_010_000)
            r.neutralEcho(1_011_000)
            r.input(1_012_000)
            assertEquals(fault, LinkCommand(2, "stop"), r.state.command())
            assertTrue(r.state.view.connected)
        }
    }

    @Test fun faultRacingWithAutomaticArmCannotPublishActiveInput() {
        val r = Rig()
        r.drive()
        r.pause()
        r.ack(1_006_000, 3)
        r.state.setInteractive(true, 1_007_000)
        r.neutralEcho(1_008_000)
        assertFalse(r.input(1_009_000).armed)
        assertEquals(LinkCommand(3, "arm"), r.state.command())

        // A Receiver disarm advanced the epoch before it processed the automatic arm.
        r.ack(1_010_000, 5, armed = true)
        assertEquals(LinkCommand(4, "stop"), r.state.command())
        assertFalse(r.input(1_011_000).armed)
        r.ack(1_012_000, 6)
        r.neutralEcho(1_013_000)
        r.input(1_014_000)
        assertEquals(LinkCommand(4, "stop"), r.state.command())
    }

    @Test fun independentRecoveryKeepsItsDeadlineWhileBackgrounded() {
        val r = Rig()
        r.drive()
        r.ack(1_004_000, 3, recovering = true)
        r.state.setInteractive(false, 1_005_000)
        assertTrue(r.input(1_006_000).suspend)
        assertEquals(DrivePhase.RECOVERING, r.state.view.phase)
        assertTrue(r.input(2_004_000).stop)
        r.ack(2_005_000, 4)
        r.state.setInteractive(true, 2_006_000)
        r.neutralEcho(2_007_000)
        r.input(2_008_000)
        assertEquals("stop", r.state.command().name)
        assertTrue(r.state.view.connected)
        r.state.close(2_009_000)
        assertFalse(r.state.view.connected)
        assertNull(r.state.plan(r.snapshot(2_010_000), 2_010_000, 0))
    }

    @Test fun suspendedTouchStreamCannotReplayControlsOnReturn() {
        val r = Rig()
        val down = TouchPointer(1, 100f, 150f)
        val moved = TouchPointer(1, 100f, 20f)
        assertTrue(r.touch.dispatch(TouchAction.DOWN, 0, listOf(down)))
        r.touch.dispatch(TouchAction.MOVE, 0, listOf(moved))
        assertTrue(r.engine.output().throttle > 0f)
        r.touch.clearForSuspension()
        r.touch.dispatch(TouchAction.MOVE, 0, listOf(moved))
        assertFalse(r.touch.dispatch(TouchAction.POINTER_DOWN, 1, listOf(moved, TouchPointer(2, 100f, 20f))))
        assertEquals(Controls(), r.engine.output())
        assertTrue(r.touch.dispatch(TouchAction.DOWN, 0, listOf(down)))
    }
}
