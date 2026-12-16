package com.drivebench.controller

import java.nio.ByteBuffer
import java.nio.ByteOrder
import org.junit.Assert.*
import org.junit.Test

class DigitalPlanOwnershipTest {
    private val t = 1_010_000L
    private fun hold(s: SessionCoordinator, at: Long, key: XboxKey = XboxKey.LB) =
        s.digitalDown(key, DigitalGesture.HOLD, at, at).also { assertNotEquals(0L, it) }

    private fun encode(p: SendPlan, sample: PhoneSnapshot, sent: Long, seq: Long): ByteBuffer {
        val key = ByteArray(32)
        val packet = LanWire.InputEncoder(LanWire.PacketMac(key), true, if (p.extended) p.digitalStorage else null)
        packet.encode(1, seq, p.epoch, sample, sent, p.armed, p.stop, p.suspend, p.buttonInteractive, 0, false)
        assertTrue(LanWire.authentic(packet.bytes, packet.bytes.size - 16, key))
        return ByteBuffer.wrap(packet.bytes).order(ByteOrder.LITTLE_ENDIAN)
    }

    @Test fun privateDeadlineDoesNotRetireCurrentOwnerWithOrWithoutRevisionChange() {
        for (age in listOf(49_999L, 50_000L, 51_000L)) for (add in listOf(false,true)) {
            var commit = t + age
            lateinit var gate: Any
            val s = drivingDigital(t, clock = { check(Thread.holdsLock(gate)); commit })
            gate = s.javaClass.getDeclaredField("gate").apply { isAccessible = true }.get(s)!!
            hold(s,t+1)
            val first = s.drivingSample(t)
            val p = s.plan(first,t+1,t)!!
            val original = encode(p,first,t+1,2)
            for (i in 1..6) s.publishDigital(s.drivingSample(t+i*8000))
            if (add) {
                hold(s,t+48000,XboxKey.RB)
                val tap = s.digitalDown(XboxKey.A,DigitalGesture.TAP,t+45000,t+48000)
                assertNotEquals(0L,tap)
                s.digitalFinish(XboxKey.A,tap,t+48001,t+48001,true)
            }
            assertEquals(age < 50_000,s.sending(2,p,t+1))
            assertTrue(p.extended && !p.reencode)
            val next = s.drivingSample(t+48000)
            commit++
            val q = s.plan(next,commit,commit)!!
            val bytes = encode(q,next,commit,3)
            assertEquals(5,bytes[4].toInt())
            assertEquals(original.getInt(76),bytes.getInt(76))
            assertEquals(if (add) 768 else 256,bytes.getShort(72).toInt())
            assertEquals(if (add) (commit-t-48001).toInt() else -1,bytes.getShort(100).toInt())
            assertEquals(t+48000,bytes.getLong(24)-bytes.getShort(74))
            assertTrue(s.sending(3,q,commit))
        }
    }

    @Test fun ownerAheadOfSenderClockCannotLoseLiveContactsOrPreannounceNewEdges() {
        for (age in listOf(49_999L,50_000L)) {
            val s = drivingDigital(t)
            val old = s.drivingSample(t+50000-age)
            // Owner heartbeats continued, including one after the sampled clock.
            for (offset in listOf(16000L,32000L,48000L,50001L)) s.publishDigital(s.drivingSample(t+offset))
            hold(s,t+50002)
            val p = s.plan(old,t+50000,t+50000)
            if (age == 50000L) assertNull(p) else {
                assertTrue(p!!.extended)
                assertEquals(old.producedUs,p.digitalStorage.publishedUs)
                assertEquals(0,p.digitalStorage.held)
                assertEquals(0,p.digitalStorage.contacts[8])
            }
            val next = s.drivingSample(t+50001)
            assertNull(s.planInto(SendPlan(0,false,false),old,t+52000,t+52000) { next })
            val q = s.plan(next,t+52001,t+52001)!!
            assertEquals(256,q.digitalStorage.held)
            assertTrue(s.sending(3,q,t+52001))
        }
    }

    @Test fun genuineGapRetiresOldTicketWhetherSenderOrOwnerReturnsFirst() {
        for (senderFirst in listOf(true,false)) {
            val s = drivingDigital(t)
            val ticket = hold(s,t+1)
            val first = s.drivingSample(t)
            val p = s.plan(first,t+2,t)!!
            encode(p,first,t+2,2)
            if (senderFirst) {
                assertFalse(s.sending(2,p,t+2,t+50000))
                assertTrue(!p.extended && p.reencode)
                assertEquals(4,encode(p,first,t+2,2)[4].toInt())
                assertTrue(s.sending(2,p,t+2,t+50000))
            }
            val resumed = s.drivingSample(t+51000)
            s.publishDigital(resumed)
            s.digitalFinish(XboxKey.LB,ticket,t+51001,t+51001,true)
            val released = s.plan(resumed,t+51002,t+51002)!!
            assertTrue(released.extended && released.digitalStorage.held == 0)
            assertTrue(released.digitalStorage.tapsUs.all { it == 0L })
            hold(s,t+51003)
            if (!senderFirst) {
                assertFalse(s.sending(2,p,t+2,t+51004))
                assertFalse(p.reencode)
            }
            val next = s.plan(resumed,t+51005,t+51005)!!
            assertEquals(256,next.digitalStorage.held)
            assertEquals(3,next.digitalStorage.contacts[8])
            assertTrue(s.sending(3,next,t+51005))
        }
    }

    @Test fun captureBeforeCancellationBoundaryCannotBorrowNewLifetime() {
        val s = drivingDigital(t)
        hold(s,t+1)
        val old = s.drivingSample(t)
        s.cancelDigital(t+3)
        val next = s.drivingSample(t+6)
        s.publishDigital(next)
        hold(s,t+7)
        assertNull(s.plan(old,t+5,t+5))
        val q = s.plan(next,t+8,t+8)!!
        assertEquals(256,q.digitalStorage.held)
        assertTrue(s.sending(3,q,t+8))
    }

    @Test fun correctionRetryExpiresPrivatelyAndPreservesReplacement() {
        val s = drivingDigital(t)
        val id = hold(s,t+1)
        hold(s,t+1,XboxKey.RB)
        val old = s.drivingSample(t)
        val plan = s.plan(old,t+2,t)!!
        encode(plan,old,t+2,2)
        s.digitalFinish(XboxKey.LB,id,t+5,t+5,false)
        assertFalse(s.sending(2,plan,t+2,t+6))
        assertTrue(plan.reencode)
        assertEquals(512,encode(plan,old,t+2,2).getShort(72).toInt())
        val next = s.drivingSample(t+44000)
        s.publishDigital(next)
        hold(s,t+45000)
        assertFalse(s.sending(2,plan,t+2,t+51000))
        assertFalse(plan.reencode)
        assertEquals(768,s.plan(next,t+51001,t+51001)!!.digitalStorage.held)
    }

    @Test fun globalAndContactWrapAndHalfRangeMismatchNeverAuthorizeOldPlan() {
        for (start in listOf(-1,Int.MAX_VALUE,0)) {
            val s = drivingDigital(t)
            val digital = s.javaClass.getDeclaredField("digital").apply { isAccessible=true }.get(s) as DigitalInput
            val fields = digital.javaClass.getDeclaredField("fields").apply { isAccessible=true }.get(digital) as LanWire.DigitalFields
            fields.generation = start
            fields.contacts[8] = -2
            hold(s,t+1)
            val plan = s.plan(s.drivingSample(t),t+2,t)!!
            assertEquals(-1,plan.digitalStorage.contacts[8])
            s.cancelDigital(t+3)
            s.publishDigital(s.drivingSample(t+4))
            hold(s,t+5)
            if (start == 0) plan.digitalStorage.generation = fields.generation xor Int.MIN_VALUE
            assertFalse(s.sending(2,plan,t+2,t+6))
            assertFalse(plan.reencode)
            val next = s.plan(s.drivingSample(t+4),t+7,t+7)!!
            val bytes = encode(next,s.drivingSample(t+4),t+7,3)
            assertEquals(start+1,bytes.getInt(76))
            assertEquals(1,bytes.getInt(108+8*4))
            assertTrue(s.sending(3,next,t+7))
        }
    }

    @Test fun navigationCannotRenewOrReopenWithdrawnInput() {
        for (reason in listOf("expired", "focus", "modal", "posture", "session")) {
            val s = drivingDigital(t)
            hold(s, t+1)
            when (reason) {
                "focus" -> s.setInteractive(false, t+2)
                "modal" -> s.withdrawForModal(t+2)
                "posture" -> s.suspendGyroPosture(t+2)
                "session" -> s.close(t+2)
            }
            val at = if (reason == "expired") t+50_000 else t+3
            s.changeTruckPage(at)
            assertEquals(reason, 0L, s.digitalDown(XboxKey.X, DigitalGesture.TAP, at+1, at+1))
        }
    }

    @Test fun pageGenerationRejectsOldPlanWithoutWithdrawingNewTapsOrMovement() {
        val s = drivingDigital(t)
        val sample = s.drivingSample(t)
        hold(s, t+1)
        val old = s.plan(sample, t+2, t)!!
        val before = encode(old, sample, t+2, 2)
        repeat(3) { s.changeTruckPage(t+3+it) }
        for (key in listOf(XboxKey.X, XboxKey.A)) {
            val ticket = s.digitalDown(key, DigitalGesture.TAP, t+5000, t+5000)
            assertNotEquals(0L, ticket)
            s.digitalFinish(key, ticket, t+6000, t+6000, true)
        }
        assertFalse(s.sending(2, old, t+2, t+7000))
        assertFalse(old.reencode)
        val next = s.plan(sample, t+8000, t)!!
        val packet = encode(next, sample, t+8000, 3)
        assertEquals(5, packet[4].toInt())
        assertEquals(before.getInt(76)+3, packet.getInt(76))
        assertEquals(0, packet.getShort(72).toInt())
        assertEquals(8000, packet.getShort(74).toInt())
        assertEquals(2000, packet.getShort(104).toInt())
        assertEquals(2000, packet.getShort(100).toInt())
        assertTrue(next.armed && packet.getShort(58).toInt() != 0)
        assertTrue(s.sending(3, next, t+8000))
    }
}
