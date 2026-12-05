package com.drivebench.controller

import java.nio.ByteBuffer
import java.nio.ByteOrder
import org.junit.Assert.*
import org.junit.Test

class BackgroundConnectionTest {
    private class Rig {
        val state = SessionCoordinator(PauseHistory())
        val engine = ControlEngine()
        val touch = TouchInputDispatcher(engine) { _, _ -> Role.PEDALS }
        var sequence = 0L

        fun ack(at: Long, epoch: Long, command: Long = state.command().id, armed: Boolean = false,
                recovering: Boolean = false, sync: Boolean = true, terminal: Boolean = false) {
            state.ack(ControlAck(armed, true, sync, epoch, command, "Receiver state", true, recovering, terminal = terminal), at)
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
            assertTrue(state.activateAt(1_002_000, epoch = 1))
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
        assertEquals(LinkCommand(1, "arm"), r.state.command())
        assertEquals(DrivePhase.ARM_PENDING, r.state.view.phase)
    }

    @Test fun firstPairingUsesTheCockpitPublisherAndStartsWithFreshControls() {
        val r = Rig()
        r.engine.down(1, Role.PEDALS, 100f, 120f)
        r.engine.move(1, 100f, 20f)
        assertTrue(r.engine.output().throttle > 0f)
        r.connect()
        fun published(at: Long) = checkNotNull(r.engine.inputForSession(r.state.view, at, at, 0, true))
        val neutral = published(1_002_000)
        assertEquals(Controls(), neutral.controls)
        assertTrue(r.engine.contacts.isEmpty())
        assertFalse(r.input(1_002_000, neutral).armed)
        assertEquals(LinkCommand(), r.state.command())
        r.state.feedback(r.sequence, 0, 1_002_001)
        assertFalse(r.input(1_003_000, published(1_003_000)).withoutInput)
        assertEquals(LinkCommand(1, "arm"), r.state.command())
        r.ack(1_004_000, 2, armed = true)
        assertNull(r.state.plan(neutral, 1_004_001, 0))
        val first = published(1_005_000)
        val armed = r.input(1_005_000, first)
        assertTrue(armed.armed)
        assertEquals(0L, armed.gameTapUs)
        assertEquals(Controls(), first.controls)
        assertTrue(r.engine.down(2, Role.PEDALS, 100f, 120f))
        r.engine.move(2, 100f, 20f)
        assertTrue(published(1_006_000).controls.throttle > 0f)
    }

    @Test fun slowArmAcknowledgementCanReceiveOnlyFreshNeutralEvidence() {
        val r = Rig()
        r.connect()
        r.neutralEcho(1_001_000)
        val requested = r.input(1_002_000)
        assertEquals(DrivePhase.ARM_PENDING, r.state.view.phase)
        assertFalse(requested.armed)

        // The original neutral proof has expired at the Receiver. The phone is still interactive.
        val now = 1_110_000L
        val snapshot = r.snapshot(now)
        val pending = r.input(now, snapshot)
        assertFalse(pending.withoutInput)
        assertFalse(pending.armed || pending.stop || pending.suspend || pending.buttonInteractive)
        val wire = LanWire.input(7, r.sequence, pending.epoch, ByteArray(32), snapshot, now,
            pending.armed, pending.stop, pending.suspend, buttonProtocol = true)
        assertEquals(2, ByteBuffer.wrap(wire).order(ByteOrder.LITTLE_ENDIAN).getShort(6).toInt())
        assertTrue(wire.sliceArray(48..59).all { it == 0.toByte() })
        for (invalid in listOf(snapshot.copy(controls = Controls(steering = 1f)),
            snapshot.copy(producedUs = now - 50_001), snapshot.copy(recoveryEpoch = 2),
            snapshot.copy(gyro = true, sensorUs = now, gyroPoseNeutral = true))) {
            assertTrue(r.state.plan(invalid, now, r.state.lastFeedbackUs)!!.withoutInput)
        }

        r.ack(now + 1, 2, armed = true)
        assertFalse(r.state.sending(r.sequence + 1, pending, now + 2))
        assertEquals(DrivePhase.DRIVING, r.state.view.phase)
    }

    @Test fun previousGenerationPausedSnapshotCannotTerminateTheNewGrant() {
        val r = Rig()
        r.connect()
        r.neutralEcho(1_001_000)
        val previous = r.snapshot(1_002_000)
        r.input(1_002_000, previous)
        r.ack(1_003_000, 2, armed = true)

        assertNull(r.state.plan(previous, 1_053_000, r.state.lastFeedbackUs))
        val afterGrace = r.input(1_053_001, previous)
        assertEquals(DrivePhase.RECOVERING, r.state.view.phase)
        assertFalse(afterGrace.armed)
        assertTrue(afterGrace.suspend)
        assertNull(afterGrace.disconnect)
        val stillPrevious = r.input(1_080_000, previous)
        assertFalse(stillPrevious.armed)
        assertTrue(stillPrevious.suspend)
        assertNull(stillPrevious.disconnect)
        r.ack(1_081_000, 3, recovering = true)
        assertTrue(r.input(1_082_000, previous).suspend)
        val current = r.snapshot(1_083_000).copy(enabled = true, disabledReason = DisabledReason.NONE)
        val recovery = r.input(1_083_000, current)
        assertEquals(3L, recovery.epoch)
        assertTrue(recovery.armed)
        assertFalse(recovery.suspend)
    }

    @Test fun currentGenerationPausedSnapshotStillEndsUnexpectedlyInactiveControls() {
        val r = Rig()
        r.drive()
        val plan = r.state.plan(r.snapshot(1_054_000), 1_054_000, r.state.lastFeedbackUs)!!
        assertFalse(plan.armed)
        assertTrue(plan.disconnect!!.contains(PauseCause.INPUT_DISABLED.message))
    }

    @Test fun pendingGyroArmRequiresMeasuredNeutralPoseAndFreshSensor() {
        val r = Rig()
        r.connect()
        fun gyro(at: Long) = r.snapshot(at).copy(gyro = true, sensorUs = at, gyroPoseNeutral = true)
        r.input(1_001_000, gyro(1_001_000))
        r.state.feedback(r.sequence, 0, 1_001_001, r.sequence)
        r.input(1_002_000, gyro(1_002_000))
        assertTrue(r.state.command().gyro)

        val now = 1_110_000L
        val neutral = gyro(now)
        val plan = r.input(now, neutral)
        assertFalse(plan.armed || plan.withoutInput)
        assertTrue(r.state.plan(neutral.copy(gyroPoseNeutral = false), now, r.state.lastFeedbackUs)!!.withoutInput)
        assertTrue(r.state.plan(neutral.copy(sensorUs = now - 50_001), now, r.state.lastFeedbackUs)!!.withoutInput)
        assertTrue(r.state.plan(neutral.copy(sensorReady = false), now, r.state.lastFeedbackUs)!!.withoutInput)
        r.state.setInteractive(false, now + 1)
        assertFalse(r.state.sending(r.sequence + 1, plan, now + 2))
        assertTrue(r.state.plan(gyro(now + 2), now + 2, r.state.lastFeedbackUs)!!.withoutInput)
    }

    @Test fun backgroundReleaseUsesTlsAndForegroundRequiresNewNeutralProofAndOneArm() {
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
        assertEquals(LinkCommand(4, "stop"), r.state.command())
        assertTrue(r.input(1_012_000).withoutInput)
        r.ack(1_013_000, 4, command = 3, armed = true)
        assertEquals(LinkCommand(4, "stop"), r.state.command())
        r.ack(1_014_000, 5)
        r.state.setInteractive(true, 1_015_000)
        r.neutralEcho(1_016_000)
        r.input(1_017_000)
        assertEquals(LinkCommand(5, "arm"), r.state.command())
        assertTrue(r.state.view.connected)
    }

    @Test fun disconnectAndTerminalReceiverFaultCannotActivateControls() {
        val disconnect = Rig()
        disconnect.drive()
        disconnect.state.requestDisconnect(1_005_000)
        disconnect.ack(1_006_000, 3)
        disconnect.neutralEcho(1_007_000)
        assertFalse(disconnect.state.activateAt(1_008_000))
        assertEquals(LinkCommand(2, "stop"), disconnect.state.command())

        val fault = Rig()
        fault.drive()
        fault.pause()
        fault.ack(1_006_000, 4, terminal = true)
        fault.state.setInteractive(true, 1_010_000)
        assertNotNull(fault.state.plan(fault.snapshot(1_011_000), 1_011_000, 0)?.disconnect)
    }

    @Test fun unexpectedEpochRacingAnAutomaticArmCannotPublishActiveInput() {
        val r = Rig()
        r.drive()
        r.pause()
        r.ack(1_006_000, 3)
        r.state.setInteractive(true, 1_007_000)
        r.neutralEcho(1_008_000)
        assertFalse(r.input(1_009_000).armed)
        assertEquals(LinkCommand(3, "arm"), r.state.command())
        r.ack(1_010_000, 5, armed = true)
        val terminal = checkNotNull(r.state.plan(r.snapshot(1_011_000), 1_011_000, 0))
        assertFalse(terminal.armed)
        assertNotNull(terminal.disconnect)
    }

    @Test fun modeChangeAndRecenterRequireNewNeutralProofAndCalibration() {
        val r = Rig()
        r.drive()
        r.state.release(PauseCause.MODE_CHANGED, 1_004_000)
        r.ack(1_005_000, 3)
        r.neutralEcho(1_006_000)
        val uncalibrated = r.snapshot(1_007_000).copy(gyro = true, sensorReady = false)
        r.input(1_007_000, uncalibrated)
        assertEquals(LinkCommand(2, "stop"), r.state.command())
        r.state.release(PauseCause.CENTER_CHANGED, 1_008_000)
        assertFalse(r.state.activateAt(1_009_000, gyro = true))
        r.neutralEcho(1_010_000)
        assertTrue(r.state.activateAt(1_011_000, gyro = true))
        r.ack(1_012_000, 4, armed = true)
        assertEquals(DrivePhase.DRIVING, r.state.view.phase)
        assertEquals(0L, r.input(1_013_000, r.snapshot(1_013_000).copy(enabled = true,
            disabledReason = DisabledReason.NONE)).gameTapUs)
    }

    @Test fun independentRecoveryKeepsItsDeadlineWhileBackgrounded() {
        val r = Rig()
        r.drive()
        r.ack(1_004_000, 3, recovering = true)
        r.state.setInteractive(false, 1_005_000)
        assertTrue(r.input(1_006_000).suspend)
        assertEquals(DrivePhase.RECOVERING, r.state.view.phase)
        val terminal = r.state.plan(r.snapshot(2_004_000), 2_004_000, 0)
        assertNotNull(terminal?.disconnect)
        assertFalse(terminal!!.armed)
        r.state.setInteractive(true, 2_006_000)
        assertFalse(r.state.activateAt(2_007_000))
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
