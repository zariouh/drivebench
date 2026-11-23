package com.drivebench.controller

import org.junit.Assert.*
import org.junit.Test

class CockpitReadoutScheduleTest {
    private class Rig {
        var now = 1_000_000L
        val original = now
        var notifications = 0
        val state = SessionCoordinator(PauseHistory()).apply {
            connected()
            ack(ControlAck(false, true, true, 1, 0, "", true), now)
            freshnessClock = { now }
            resumeAvailabilityChanged = { notifications++ }
        }
        private val hud = CockpitHud()
        var action = CockpitAction.HIDDEN
        var text = ""
        var posts = 0
        var paints = 0
        private var callback: Runnable? = null
        private var runAt = Long.MAX_VALUE
        private val schedule = CockpitReadoutSchedule({ now }, { task, delayMs ->
            assertNull("exactly one pending readout", callback)
            callback = task
            runAt = now + delayMs * 1000
            posts++
        }, { task ->
            assertSame(callback, task)
            callback = null
            runAt = Long.MAX_VALUE
        }) { paint() }

        fun advance(at: Long) {
            assertTrue(at >= now)
            while (runAt <= at) {
                now = runAt
                val task = callback!!
                callback = null
                runAt = Long.MAX_VALUE
                task.run()
            }
            now = at
        }

        fun echo(sequence: Long, sent: Long, flags: Int = 0) {
            assertTrue(state.sending(sequence, SendPlan(state.view.epoch, false, false), sent))
            state.feedback(sequence, flags, now)
        }

        fun paint() {
            val status = state.cockpitConnection(now)
            val p = ConnectionPolicy.present(status.view, true, status.feedbackFresh)
            action = CockpitAction.select(status, p, true)
            text = hud.select(status.view, p, true, status.pauseReason, false, true, true, false, now / 1000)?.text.orEmpty()
            paints++
            schedule.schedule(if (action == CockpitAction.RESUME) status.evidence.resumeCutoffUs() else Long.MAX_VALUE)
        }

        fun stopReadout() = schedule.stop()
    }

    @Test fun measuredDelaysFitTheExtendedDeadlineWithoutChangingPausedCopy() {
        // Original input to feedback arrival in µs, from the three visible dips.
        for ((oldArrival, nextSent, nextArrival) in listOf(
            Triple(14_575L, 34_376L, 106_947L),
            Triple(22_256L, 71_260L, 110_951L),
            Triple(16_783L, 87_155L, 111_773L))) {
            val r = Rig()
            val start = r.original
            r.advance(start + oldArrival)
            r.echo(1, start)
            r.paint()
            assertEquals(CockpitAction.RESUME, r.action)
            val readyText = r.text
            r.advance(start + nextArrival)
            assertEquals(CockpitAction.RESUME, r.action)
            assertEquals(ResumeBlock.NONE, r.state.cockpitConnection(r.now).resumeBlock())
            r.echo(2, start + nextSent)
            assertEquals(1, r.notifications) // Eligibility stayed true during the gap.
            r.paint()
            assertEquals(CockpitAction.RESUME, r.action)
            assertEquals(readyText, r.text)
            assertEquals("Paused · Keep controls neutral", r.text)
            assertEquals(LinkCommand(), r.state.command())
            r.stopReadout()
        }
    }

    @Test fun buttonStillDisablesAtTheExtendedDeadlineAndFreshProofWakesTheReadout() {
        val r = Rig()
        val start = r.original
        r.advance(start + 12_000)
        r.echo(1, start)
        r.paint()
        val readyText = r.text
        r.advance(start + 150_000)
        assertEquals(CockpitAction.RESUME, r.action)
        r.advance(start + 151_000) // Android's Handler schedules at millisecond resolution.
        assertEquals(CockpitAction.WAIT, r.action)
        assertEquals(readyText, r.text)
        assertEquals(ResumeBlock.NEUTRAL_PROOF_EXPIRED, r.state.cockpitConnection(r.now).resumeBlock())
        assertEquals(1, r.notifications)
        r.echo(2, start + 141_000)
        assertEquals(2, r.notifications)
        r.paint()
        assertEquals(CockpitAction.RESUME, r.action)
        assertEquals(LinkCommand(), r.state.command())
    }

    @Test fun staleUiClockCannotAuthorizeResumeAfterWaitingForTheCoordinator() {
        val r = Rig()
        r.echo(1, r.original)
        r.paint()
        val tapSample = r.original + 150_000
        r.advance(tapSample + 1)
        assertEquals(ResumeBlock.FEEDBACK_EXPIRED, r.state.cockpitConnection(r.now).resumeBlock())
        assertFalse(r.state.arm(false, tapSample, 1))
        assertEquals(LinkCommand(), r.state.command())
    }

    @Test fun steadyFeedbackDoesNotPostPerPacketAndReadoutStopsInBackground() {
        val r = Rig()
        r.echo(1, r.original)
        r.paint()
        for (sequence in 2L..100L) {
            r.advance(r.original + (sequence - 1) * 35_000)
            r.echo(sequence, r.now - 12_000)
            assertEquals(CockpitAction.RESUME, r.action)
        }
        assertEquals(1, r.notifications)
        assertTrue(r.posts < 60)
        r.stopReadout()
        val paints = r.paints
        r.advance(r.now + 1_000_000)
        assertEquals(paints, r.paints)
    }

    @Test fun ackEpochAndRealStopInvalidateTheActionWithoutGrantingResume() {
        val r = Rig()
        r.echo(1, r.now)
        r.paint()
        val oldAction = RenderedCockpitAction(r.action, 1, 1)
        r.state.ack(ControlAck(false, false, true, 1, 0, "", true), r.now)
        assertEquals(2, r.notifications)
        r.paint()
        assertEquals(CockpitAction.WAIT, r.action)
        assertTrue(r.text.endsWith("Waiting for PC"))
        assertFalse(r.state.arm(false, r.now, 1))
        r.state.ack(ControlAck(false, true, true, 2, 0, "", true), r.now)
        r.echo(2, r.now)
        oldAction.dispatch({ fail("stale Resume routed to Stop") }, { _, epoch ->
            assertFalse(r.state.arm(false, r.now, epoch))
        })
        assertTrue(r.state.arm(false, r.now, 2))
        r.state.stop(PauseCause.STOP_BUTTON, r.now)
        r.paint()
        assertEquals(CockpitAction.WAIT, r.action)
        assertFalse(r.state.arm(false, r.now, 2))
    }
}
