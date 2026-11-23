package com.drivebench.controller

import java.io.StringWriter
import org.junit.Assert.*
import org.junit.Test

class HudTransitionRecorderTest {
    private class Rig {
        val triggers = mutableListOf<Long>()
        val recorder = HudTransitionRecorder(triggers::add)
        val coordinator = SessionCoordinator(PauseHistory()).apply {
            hud = recorder
            flightSession = 192
            connected(900_000)
            ack(ControlAck(false, true, true, 1, 0, "Private view reason", true), 990_000)
        }
        val hud = CockpitHud()
        var lastVisual: CockpitNotice? = null

        fun echo(sequence: Long, sent: Long, arrived: Long, flags: Int = 0) {
            assertTrue(coordinator.sending(sequence, SendPlan(coordinator.view.epoch, false, false), sent))
            coordinator.feedback(sequence, flags, arrived, sequence + 50, arrived - 5, sent + 100, arrived - 55)
        }
        fun paint(at: Long, visible: Boolean = true, gyroReady: Boolean = true,
                  localPaused: Boolean = true): CockpitAction {
            val status = coordinator.cockpitConnection(at, session = coordinator.flightSession)
            val paused = localPaused || status.pausedForDisplay
            val p = ConnectionPolicy.present(status.view, paused, status.feedbackFresh)
            val notice = hud.select(status.view, p, paused, status.pauseReason, !gyroReady, true,
                gyroReady, false, at / 1000, visible)
            val action = CockpitAction.select(status, p, gyroReady)
            recorder.rendered(status, notice?.state ?: HudState.HIDDEN, action, gyroReady,
                foreground = true, visible = visible, changed = notice != lastVisual,
                textChanged = notice?.text != lastVisual?.text)
            lastVisual = notice
            return action
        }
    }

    @Test fun capturesExactDeadlineEchoAndPreAndPostTriggerContext() {
        val r = Rig()
        r.echo(10, 1_000_000, 1_009_000)
        assertEquals(CockpitAction.RESUME, r.paint(1_150_000))
        assertEquals(CockpitAction.WAIT, r.paint(1_150_001))
        assertFalse(r.coordinator.arm(false, 1_150_001, 1))
        assertEquals(CockpitAction.WAIT, r.paint(1_159_001))
        r.coordinator.feedback(10, 0, 1_160_000, 61) // Authenticated status is fresh, its echo is a duplicate.
        assertEquals(CockpitAction.WAIT, r.paint(1_160_000))
        r.echo(13, 1_162_000, 1_171_000)
        assertEquals(CockpitAction.RESUME, r.paint(1_171_000))
        val incident = r.triggers.single()
        r.coordinator.stop(PauseCause.STOP_BUTTON, 1_200_000)
        assertEquals(CockpitAction.WAIT, r.paint(1_200_000))
        r.recorder.preserve(incident)
        val render = r.recorder.snapshot().filter { it.event == HudEvent.RENDER }
        assertEquals(listOf(HudState.TAP_RESUME, HudState.WAITING_NEUTRAL, HudState.WAITING_PC,
            HudState.WAITING_NEUTRAL, HudState.TAP_RESUME, HudState.WAITING_PC), render.map { it.to })
        val expiry = render[1]
        assertFalse(expiry.textChanged)
        assertEquals(ResumeBlock.NEUTRAL_PROOF_EXPIRED, expiry.block)
        assertEquals(150_001L, expiry.status.evidence.proofAge(expiry.status.sampledAtUs))
        assertEquals(141_001L, expiry.status.evidence.feedbackAge(expiry.status.sampledAtUs))
        assertEquals(10L, expiry.status.evidence.proofSequence)
        assertEquals(ResumeBlock.FEEDBACK_EXPIRED, render[2].block)
        assertTrue(render[2].textChanged)
        assertEquals(FlightReason.DUPLICATE, render[3].status.evidence.echoResult)
        assertEquals(13L, render[4].status.evidence.proofSequence)
        assertEquals(1_171_000L - 5, render[4].status.evidence.socketReceiptUs)
        assertTrue(r.recorder.snapshot().any { it.event == HudEvent.RESUME && it.block == ResumeBlock.NEUTRAL_PROOF_EXPIRED })
        val csv = StringWriter().also(r.recorder::write).toString()
        assertFalse(csv.contains("Private view reason"))
        assertTrue(csv.lineSequence().any { it.startsWith("$incident,") && ",STOP," in it })
        assertTrue(csv.lineSequence().filter { it.isNotEmpty() }.map { it.count { c -> c == ',' } }.distinct().count() == 1)
    }

    @Test fun stableRefreshEquivalentAckAndRegularFeedbackDoNotRecordNewRowsOrFlicker() {
        val r = Rig()
        r.echo(1, 1_000_000, 1_010_000)
        r.paint(1_010_000)
        val rows = r.recorder.snapshot()
        for (i in 1L..1000) {
            val at = 1_010_000 + i * 50_000
            r.coordinator.ack(ControlAck(false, true, true, 1, 0, "Private view reason", true), at)
            r.echo(i + 1, at - 9_000, at)
            assertEquals(CockpitAction.RESUME, r.paint(at))
            assertEquals(CockpitAction.RESUME, r.paint(at + 13_000))
        }
        assertEquals(rows, r.recorder.snapshot())
        assertTrue(r.triggers.isEmpty())
    }

    @Test fun deliberateStopReconnectAndHiddenHudDoNotQualifyAsFlicker() {
        val r = Rig()
        r.echo(1, 1_000_000, 1_009_000)
        r.paint(1_009_000)
        r.coordinator.stop(PauseCause.STOP_BUTTON, 1_011_000)
        r.paint(1_011_000)
        r.coordinator.ack(ControlAck(false, true, true, 2, 1, "", true), 1_013_000)
        r.echo(2, 1_020_000, 1_023_000)
        r.paint(1_023_000)
        r.paint(1_176_000, visible = false)
        r.echo(3, 1_180_000, 1_189_000)
        r.paint(1_189_000)
        r.paint(1_331_000)
        r.recorder.lifecycle(HudEvent.BACKGROUND, r.coordinator.cockpitConnection(1_332_000, session = 192))
        r.coordinator.close(1_333_000)
        r.paint(1_334_000)
        val reconnect = SessionCoordinator(PauseHistory()).apply {
            flightSession = 193
            hud = r.recorder
            connected(1_335_000)
        }
        r.recorder.lifecycle(HudEvent.FOREGROUND, reconnect.cockpitConnection(1_336_000, session = 193))
        assertTrue(r.triggers.isEmpty())
        assertTrue(r.recorder.snapshot().any { it.event == HudEvent.SESSION_CLOSE && it.status.session == 192L })
        assertTrue(r.recorder.snapshot().any { it.event == HudEvent.SESSION_OPEN && it.status.session == 193L })
    }

    @Test fun renderedStopCanNeverDispatchResumeAndStaleEpochIsRejected() {
        val r = Rig()
        r.echo(1, 1_000_000, 1_009_000)
        // The engine can still carry unpaused offline bookkeeping while the link is paused.
        assertEquals(CockpitAction.RESUME, r.paint(1_009_000, localPaused = false))
        val events = mutableListOf<String>()
        val stop = RenderedCockpitAction(CockpitAction.STOP, 192, 1)
        stop.dispatch({ events += "stop" }, { _, _ -> events += "unexpected resume" })
        assertEquals(listOf("stop"), events)
        r.coordinator.ack(ControlAck(false, true, true, 2, 0, "", true), 1_010_000)
        r.echo(2, 1_012_000, 1_020_000)
        assertFalse(r.coordinator.arm(false, 1_020_000, expectedEpoch = 1))
        assertEquals(LinkCommand(), r.coordinator.command())
        assertTrue(r.recorder.snapshot().any { it.block == ResumeBlock.RENDER_EPOCH_CHANGED })
        assertTrue(r.coordinator.arm(false, 1_020_000, expectedEpoch = 2))
    }

    @Test fun retainedIncidentSurvivesTheRollingRing() {
        val r = Rig()
        r.echo(1, 1_000_000, 1_009_000)
        r.paint(1_009_000)
        r.paint(1_151_000)
        r.echo(2, 1_152_000, 1_161_000)
        r.paint(1_161_000)
        val order = r.triggers.single()
        r.recorder.preserve(order)
        repeat(600) { i ->
            r.recorder.lifecycle(HudEvent.FOREGROUND, r.coordinator.cockpitConnection(1_170_000L + i))
        }
        assertEquals(512, r.recorder.snapshot().size)
        assertFalse(r.recorder.snapshot().any { it.order == order })
        assertTrue(StringWriter().also(r.recorder::write).toString().lineSequence().any { it.startsWith("$order,$order,") })
    }
}
