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

    private fun ui(state: SessionCoordinator, now: Long, disconnecting: Boolean = false):
        ConnectionPolicy.Presentation {
        val connection = state.cockpitConnection(now, disconnecting)
        return ConnectionPolicy.present(connection.view, true, connection.feedbackFresh, connection.disconnecting)
    }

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
            assertTrue(ui(state, arrived).enabled)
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
        assertTrue(ui(state, startUs + 20_000).enabled)
    }

    @Test fun delayedClockSampleCannotHideOrReviveProof() {
        val state = paused()
        state.echoNeutral(2, startUs + 35_000, startUs + 45_000)
        state.ack(readyAck, startUs + 34_000) // This callback sampled time before the new proof.
        assertTrue(state.view.neutralConfirmed)
        assertTrue(ui(state, startUs + 135_000).enabled)
        assertFalse(ui(state, startUs + 135_001).enabled)
        state.plan(pausedInput, startUs + 135_001, state.lastFeedbackUs)
        state.ack(readyAck, startUs + 135_000)
        assertFalse(state.view.neutralConfirmed)
        assertFalse(state.arm(false, startUs + 135_000))
    }

    @Test fun feedbackGapOf198MsExpiresProofAndNeverQueuesResume() {
        val state = paused()
        val hud = CockpitHud()
        fun notice(at: Long): HudState {
            val status = state.cockpitConnection(at)
            val presentation = ConnectionPolicy.present(status.view, true, status.feedbackFresh)
            return hud.select(status.view, presentation, true, null,
                false, true, true, false, at / 1000)!!.state
        }
        assertEquals(HudState.TAP_RESUME, notice(startUs + 100_000))
        assertEquals(HudState.WAITING_NEUTRAL, notice(startUs + 100_001))
        assertFalse(state.arm(false, startUs + 100_001))
        assertEquals(HudState.WAITING_PC, notice(startUs + 175_000))
        state.ack(readyAck, startUs + 200_000)
        state.feedback(1, 0, startUs + 210_000) // Exactly 198 ms since receipt; duplicate echo.
        assertEquals(HudState.WAITING_NEUTRAL, notice(startUs + 210_000))
        assertFalse(state.arm(false, startUs + 210_000))
        assertEquals(LinkCommand(), state.command())
        assertTrue(state.neutralProofReport().startsWith("Paused neutral proof expirations: 1 "))
        state.echoNeutral(2, startUs + 215_000, startUs + 225_000)
        assertEquals(HudState.TAP_RESUME, notice(startUs + 225_000))
        assertEquals(DrivePhase.PAUSED, state.view.phase)
        assertEquals(LinkCommand(), state.command())
        assertTrue(state.arm(false, startUs + 225_001))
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
                        assertTrue(ui(state, at).enabled)
                    }
                }
            )
            start.countDown()
            jobs.forEach { it.get(15, TimeUnit.SECONDS) }
        } finally { pool.shutdownNow() }
    }

    @Test fun missingRejectedRetiredAndWrongEpochEchoesCannotAuthorizeResume() {
        val state = paused()
        assertTrue(ui(state, startUs + 13_000).enabled)
        assertFalse(ui(state, startUs + 13_000, disconnecting = true).enabled)
        assertTrue(state.sending(2, SendPlan(1, false, false), startUs + 14_000))
        state.ack(readyAck.copy(epoch = 2), startUs + 15_000)
        state.feedback(2, 0, startUs + 16_000)
        assertTrue(state.sending(3, SendPlan(2, false, false), startUs + 17_000))
        state.feedback(3, 32, startUs + 18_000)
        state.feedback(99, 0, startUs + 19_000)
        assertFalse(ui(state, startUs + 19_000).enabled)
        assertFalse(state.arm(false, startUs + 19_000))
        state.echoNeutral(4, startUs + 20_000, startUs + 21_000)
        assertTrue(ui(state, startUs + 21_000).enabled)
        assertTrue(state.sending(5, SendPlan(2, false, false), startUs + 22_000))
        state.close()
        state.ack(readyAck.copy(epoch = 2), startUs + 23_000)
        state.feedback(5, 0, startUs + 24_000)
        assertFalse(state.view.neutralConfirmed)
        assertFalse(ui(state, startUs + 24_000).enabled)
        assertFalse(state.arm(false, startUs + 24_000))
        val reconnect = SessionCoordinator(PauseHistory())
        reconnect.connected()
        reconnect.ack(readyAck, startUs + 25_000)
        reconnect.feedback(5, 0, startUs + 26_000)
        assertFalse(ui(reconnect, startUs + 26_000).enabled)
        assertFalse(reconnect.arm(false, startUs + 26_000))
    }

    @Test fun stopThenResumeRequiresNewNeutralAndExplicitGrant() {
        val state = paused()
        assertTrue(state.arm(false, startUs + 13_000))
        state.ack(readyAck.copy(epoch = 2, command = 1, armed = true), startUs + 14_000)
        state.stop(PauseCause.STOP_BUTTON, startUs + 15_000)
        val stop = state.plan(pausedInput, startUs + 16_000, state.lastFeedbackUs)!!
        assertTrue(stop.stop)
        assertFalse(stop.armed)
        assertFalse(ui(state, startUs + 16_000).enabled)
        state.ack(readyAck.copy(epoch = 3, command = 2), startUs + 17_000)
        assertFalse(ui(state, startUs + 17_000).enabled)
        state.echoNeutral(2, startUs + 18_000, startUs + 19_000)
        assertTrue(ui(state, startUs + 19_000).enabled)
        assertEquals("stop", state.command().name)
        assertTrue(state.arm(false, startUs + 20_000))
        assertFalse(state.plan(pausedInput, startUs + 21_000, state.lastFeedbackUs)!!.armed)
        state.ack(readyAck.copy(epoch = 4, command = 3, armed = true), startUs + 22_000)
        assertEquals(DrivePhase.DRIVING, state.view.phase)
        assertEquals(2L, state.view.armGeneration)
    }
}
