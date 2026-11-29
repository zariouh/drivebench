package com.drivebench.controller

import com.drivebench.controller.ConnectionPolicy.present
import org.junit.Assert.*
import org.junit.Test

class PausedHudReproductionTest {
    private val start = 1_000_000L
    private class Rig {
        val link = SessionCoordinator(PauseHistory())
        private val hud = CockpitHud()
        var now = 1_000_000L
        init {
            link.connected()
            ack()
        }
        fun ack(epoch: Long = 1, ready: Boolean = true) {
            link.ack(ControlAck(false, ready, true, epoch, link.command().id, "", true), now)
        }
        fun send(seq: Long, sent: Long = now, plan: SendPlan = SendPlan(link.view.epoch, false, false)) {
            assertTrue(link.sending(seq, plan, sent))
        }
        fun feedback(echo: Long, flags: Int = 0) = link.feedback(echo, flags, now)
        fun show(): Pair<HudState, Boolean> {
            val s = link.cockpitConnection(now)
            val p = present(s.view, true, s.feedbackFresh, s.disconnecting)
            return hud.select(s.view, p, true, null, false, false, false, false, now / 1000)!!.state to p.enabled
        }
        fun assertShown(state: HudState, enabled: Boolean = false) = assertEquals(state to enabled, show())
    }

    @Test fun exactFeedbackIntervalsUseInclusiveProofAndLivenessLimits() {
        for (ms in listOf(40L, 50L, 60L, 80L, 95L, 99L, 100L, 101L, 120L, 140L, 150L, 151L, 160L, 200L)) {
            val rig = Rig()
            rig.send(1); rig.feedback(1)
            rig.assertShown(HudState.TAP_RESUME, true)
            rig.now = start + ms * 1000
            when {
                ms <= 100 -> rig.assertShown(HudState.TAP_RESUME, true)
                ms <= 150 -> rig.assertShown(HudState.WAITING_NEUTRAL)
                else -> rig.assertShown(HudState.WAITING_PC)
            }
            if (ms > 100) assertFalse(rig.link.arm(false, rig.now, 1))
            rig.send(3)
            rig.feedback(3)
            rig.assertShown(HudState.TAP_RESUME, true)
        }
    }

    @Test fun nineMillisecondsOfTransportAgeMakesNinetyFiveMillisecondGapCrossDeadline() {
        val rig = Rig()
        rig.send(1, start - 9_000); rig.feedback(1)
        rig.now += 91_000
        rig.assertShown(HudState.TAP_RESUME, true)
        rig.now++
        rig.assertShown(HudState.WAITING_NEUTRAL)
        assertFalse(rig.link.arm(false, rig.now))
        rig.now = start + 95_000
        rig.send(4, rig.now - 9_000); rig.feedback(4)
        rig.assertShown(HudState.TAP_RESUME, true)
    }

    @Test fun feedbackLivenessRecoversBeforeNeutralProofAndCannotGrantImplicitResume() {
        val rig = Rig()
        rig.send(1)
        rig.send(2)
        rig.feedback(2)
        rig.now += 150_000
        rig.assertShown(HudState.WAITING_NEUTRAL)
        rig.now++
        rig.assertShown(HudState.WAITING_PC)
        rig.feedback(2) // New authenticated feedback packet, same input echo.
        rig.assertShown(HudState.WAITING_NEUTRAL)
        rig.feedback(1) // New authenticated feedback packet, older echo.
        rig.assertShown(HudState.WAITING_NEUTRAL)
        rig.send(3, start + 1)
        rig.feedback(3) // Authenticated but original input is stale.
        rig.assertShown(HudState.WAITING_NEUTRAL)
        rig.send(4)
        rig.feedback(4, flags = 1) // PC still reports armed.
        rig.send(5)
        rig.feedback(5, flags = 32) // Receiver rejected this input.
        rig.assertShown(HudState.WAITING_NEUTRAL)
        rig.send(7) // Missing/coalesced status packets do not force stepwise proof renewal.
        rig.feedback(7)
        rig.assertShown(HudState.TAP_RESUME, true)
        assertEquals("none", rig.link.command().name)
    }

    @Test fun controlAckDoesNotRenewProofAndEpochChangeCannotReuseIt() {
        val rig = Rig()
        rig.send(1); rig.feedback(1)
        rig.assertShown(HudState.TAP_RESUME, true)
        repeat(100) {
            rig.now += 1000
            rig.ack()
            rig.assertShown(HudState.TAP_RESUME, true)
        }
        rig.now++
        rig.ack()
        rig.assertShown(HudState.WAITING_NEUTRAL)
        rig.ack(epoch = 2)
        rig.feedback(1)
        rig.assertShown(HudState.WAITING_NEUTRAL)
        rig.send(2); rig.feedback(2)
        rig.assertShown(HudState.TAP_RESUME, true)
        rig.link.stop(PauseCause.STOP_BUTTON, rig.now)
        rig.assertShown(HudState.WAITING_PC)
        rig.now++
        rig.ack(epoch = 3)
        rig.assertShown(HudState.WAITING_NEUTRAL)
        rig.send(3); rig.feedback(3)
        rig.assertShown(HudState.TAP_RESUME, true)
        rig.link.close()
        assertFalse(rig.show().second)
        assertFalse(rig.link.arm(false, rig.now))
    }
}
