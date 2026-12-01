package com.drivebench.controller

import org.junit.Assert.*
import org.junit.Test
import java.util.concurrent.CountDownLatch
import java.util.concurrent.Executors
import java.util.concurrent.TimeUnit

class ResumePublicationTest {
    private val startUs = 1_000_000L
    private val readyAck = ControlAck(false, true, true, 1, 0, "Connected", true)
    private val pausedInput = PhoneSnapshot()

    private fun paused() = SessionCoordinator(PauseHistory()).apply {
        connected()
        ack(readyAck, startUs)
        echoNeutral(1, startUs, startUs + 12_000)
    }

    private fun SessionCoordinator.echoNeutral(seq: Long, sent: Long, received: Long) {
        assertTrue(sending(seq, SendPlan(view.epoch, false, false), sent))
        feedback(seq, 0, received)
    }

    private fun eligible(state: SessionCoordinator, now: Long, disconnecting: Boolean = false): Boolean =
        state.cockpitConnection(now, disconnecting).resumeBlock() == ResumeBlock.NONE

    @Test fun normalFeedbackAndAcksKeepResumeAvailable() {
        val state = paused()
        val original = state.view
        for (seq in 2L..5_001L) {
            val sent = startUs + (seq - 1) * 55_000
            val arrived = sent + 12_000
            state.ack(readyAck, sent)
            state.echoNeutral(seq, sent, arrived)
            val plan = state.plan(pausedInput, arrived, state.lastFeedbackUs)!!
            assertFalse(plan.armed)
            assertTrue(eligible(state, arrived))
            assertSame("identical eligibility should not replace the published view", original, state.view)
        }
        assertTrue(state.neutralProofReport().endsWith(": 0"))
    }

    @Test fun consecutiveAcksDoNotInvalidateSameEpochProof() {
        val state = paused()
        val original = state.view
        repeat(200) {
            state.ack(readyAck, startUs + 20_000)
            assertSame(original, state.view)
        }
        state.ack(readyAck.copy(reason = "Paused"), startUs + 20_000)
        assertEquals("Paused", state.view.reason)
        assertTrue(state.view.neutralConfirmed)
        assertTrue(eligible(state, startUs + 20_000))
    }

    @Test fun delayedClockSampleCannotHideOrReviveProof() {
        val state = paused()
        state.echoNeutral(2, startUs + 35_000, startUs + 45_000)
        state.ack(readyAck, startUs + 34_000) // This callback sampled time before the new proof.
        assertTrue(state.view.neutralConfirmed)
        assertTrue(eligible(state, startUs + 185_000))
        assertFalse(eligible(state, startUs + 185_001))
        state.plan(pausedInput, startUs + 185_001, state.lastFeedbackUs)
        state.ack(readyAck, startUs + 185_000)
        assertFalse(state.view.neutralConfirmed)
        assertFalse(state.activateAt(startUs + 185_000))
    }

    @Test fun feedbackGapOf198MsExpiresProofAndNeverQueuesResume() {
        val state = paused()
        val hud = CockpitHud()
        fun notice(at: Long): HudState {
            val status = state.cockpitConnection(at)
            val presentation = ConnectionPolicy.present(status.view, status.feedbackFresh)
            return hud.select(status.view, presentation, null,
                false, true, true, false, at / 1000, activationBlock = status.activationBlock())!!.state
        }
        assertEquals(HudState.OTHER, notice(startUs + 150_000))
        assertEquals(HudState.WAITING_PC, notice(startUs + 150_001))
        assertFalse(state.activateAt(startUs + 150_001))
        assertEquals(HudState.WAITING_PC, notice(startUs + 175_000))
        state.ack(readyAck, startUs + 200_000)
        state.feedback(1, 0, startUs + 210_000) // Exactly 198 ms since receipt; duplicate echo.
        assertEquals(HudState.WAITING_PC, notice(startUs + 210_000))
        assertFalse(state.activateAt(startUs + 210_000))
        assertEquals(LinkCommand(), state.command())
        assertTrue(state.neutralProofReport().startsWith("Paused neutral proof expirations: 1 "))
        state.echoNeutral(2, startUs + 215_000, startUs + 225_000)
        assertEquals(HudState.OTHER, notice(startUs + 225_000))
        assertEquals(DrivePhase.PAUSED, state.view.phase)
        assertEquals(LinkCommand(), state.command())
        assertTrue(state.activateAt(startUs + 225_001))
    }

    @Test fun concurrentAckFeedbackAndSenderNeverPublishIncompletePausedView() {
        val state = paused()
        val at = startUs + 20_000
        val stable = state.view
        val pool = Executors.newFixedThreadPool(4)
        val start = CountDownLatch(1)
        try {
            val jobs = listOf(
                pool.submit { start.await(); repeat(25_000) { state.ack(readyAck, at) } },
                pool.submit { start.await(); repeat(10_000) { state.echoNeutral(it + 2L, at, at) } },
                pool.submit { start.await(); repeat(20_000) { assertFalse(state.plan(pausedInput, at, state.lastFeedbackUs)!!.armed) } },
                pool.submit {
                    start.await()
                    repeat(50_000) {
                        assertSame(stable, state.view) // Real lock-free reader of the volatile field.
                        assertTrue(eligible(state, at))
                    }
                }
            )
            start.countDown()
            jobs.forEach { it.get(15, TimeUnit.SECONDS) }
        } finally { pool.shutdownNow() }
    }

    @Test fun rejectedAndRetiredFeedbackCannotAuthorizeActivation() {
        val state = paused()
        assertTrue(eligible(state, startUs + 13_000))
        assertFalse(eligible(state, startUs + 13_000, disconnecting = true))
        assertTrue(state.sending(2, SendPlan(1, false, false), startUs + 14_000))
        state.feedback(2, 32, startUs + 16_000)
        assertTrue(state.sending(3, SendPlan(1, false, false), startUs + 17_000))
        state.feedback(3, 32, startUs + 18_000)
        state.feedback(99, 0, startUs + 19_000)
        state.plan(pausedInput, startUs + 166_000, state.lastFeedbackUs)
        assertFalse(eligible(state, startUs + 166_000))
        assertFalse(state.activateAt(startUs + 166_000))
        state.echoNeutral(4, startUs + 170_000, startUs + 171_000)
        assertTrue(eligible(state, startUs + 171_000))
        assertTrue(state.sending(5, SendPlan(1, false, false), startUs + 172_000))
        state.close()
        state.ack(readyAck.copy(epoch = 2), startUs + 173_000)
        state.feedback(5, 0, startUs + 174_000)
        assertFalse(state.view.neutralConfirmed)
        assertFalse(eligible(state, startUs + 174_000))
        assertFalse(state.activateAt(startUs + 174_000))
        val reconnect = SessionCoordinator(PauseHistory())
        reconnect.connected()
        reconnect.ack(readyAck, startUs + 175_000)
        reconnect.feedback(5, 0, startUs + 176_000)
        assertFalse(eligible(reconnect, startUs + 176_000))
        assertFalse(reconnect.activateAt(startUs + 176_000))
    }

    @Test fun stopThenResumeRequiresNewNeutralAndExplicitGrant() {
        val state = paused()
        assertTrue(state.activateAt(startUs + 13_000))
        state.ack(readyAck.copy(epoch = 2, command = 1, armed = true), startUs + 14_000)
        state.release(PauseCause.DISCONNECT_REQUESTED, startUs + 15_000)
        val stop = state.plan(pausedInput, startUs + 16_000, state.lastFeedbackUs)!!
        assertTrue(stop.withoutInput)
        assertFalse(stop.armed)
        assertFalse(eligible(state, startUs + 16_000))
        state.ack(readyAck.copy(epoch = 3, command = 2), startUs + 17_000)
        assertFalse(eligible(state, startUs + 17_000))
        state.echoNeutral(2, startUs + 18_000, startUs + 19_000)
        assertTrue(eligible(state, startUs + 19_000))
        assertEquals("stop", state.command().name)
        assertTrue(state.activateAt(startUs + 20_000))
        assertFalse(state.plan(pausedInput, startUs + 21_000, state.lastFeedbackUs)!!.armed)
        state.ack(readyAck.copy(epoch = 4, command = 3, armed = true), startUs + 22_000)
        assertEquals(DrivePhase.DRIVING, state.view.phase)
        assertEquals(2L, state.view.armGeneration)
    }
}
