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
        fun paint(at: Long, visible: Boolean = true): ResumeBlock {
            val status = coordinator.cockpitConnection(at, session = coordinator.flightSession)
            val p = ConnectionPolicy.present(status.view, status.feedbackFresh)
            val notice = hud.select(status.view, p, status.pauseReason, false, true,
                true, false, at / 1000, visible, status.activationBlock())
            recorder.rendered(status, notice?.state ?: HudState.HIDDEN, true,
                foreground = true, visible = visible, changed = notice != lastVisual,
                textChanged = notice?.text != lastVisual?.text)
            lastVisual = notice
            return status.resumeBlock()
        }
    }

    @Test fun capturesExactDeadlineEchoAndPreAndPostTriggerContext() {
        val r = Rig()
        r.echo(10, 1_000_000, 1_009_000)
        assertEquals(ResumeBlock.NONE, r.paint(1_150_000))
        assertEquals(ResumeBlock.NEUTRAL_PROOF_EXPIRED, r.paint(1_150_001))
        assertFalse(r.coordinator.activateAt(1_150_001, epoch = 1))
        assertEquals(ResumeBlock.FEEDBACK_EXPIRED, r.paint(1_159_001))
        r.coordinator.feedback(10, 0, 1_160_000, 61) // Authenticated status is fresh, its echo is a duplicate.
        assertEquals(ResumeBlock.NEUTRAL_PROOF_EXPIRED, r.paint(1_160_000))
        r.echo(13, 1_162_000, 1_171_000)
        assertEquals(ResumeBlock.NONE, r.paint(1_171_000))
        val incident = r.triggers.single()

        r.recorder.preserve(incident)
        val render = r.recorder.snapshot().filter { it.event == HudEvent.RENDER }
        assertEquals(5, render.size)
        val expiry = render[1]
        assertTrue(expiry.textChanged)
        assertEquals(ResumeBlock.NEUTRAL_PROOF_EXPIRED, expiry.block)
        assertEquals(150_001L, expiry.status.evidence.proofAge(expiry.status.sampledAtUs))
        assertEquals(141_001L, expiry.status.evidence.feedbackAge(expiry.status.sampledAtUs))
        assertEquals(10L, expiry.status.evidence.proofSequence)
        assertEquals(ResumeBlock.FEEDBACK_EXPIRED, render[2].block)
        assertEquals(FlightReason.DUPLICATE, render[3].status.evidence.echoResult)
        assertEquals(13L, render[4].status.evidence.proofSequence)
        assertEquals(1_171_000L - 5, render[4].status.evidence.socketReceiptUs)
        val csv = StringWriter().also(r.recorder::write).toString()
        assertFalse(csv.contains("Private view reason"))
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
            assertEquals(ResumeBlock.NONE, r.paint(at))
            assertEquals(ResumeBlock.NONE, r.paint(at + 13_000))
        }
        assertEquals(rows, r.recorder.snapshot())
        assertTrue(r.triggers.isEmpty())
    }

    @Test fun deliberateStopReconnectAndHiddenHudDoNotQualifyAsFlicker() {
        val r = Rig()
        r.echo(1, 1_000_000, 1_009_000)
        r.paint(1_009_000)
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
