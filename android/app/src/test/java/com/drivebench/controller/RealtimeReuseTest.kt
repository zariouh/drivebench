package com.drivebench.controller

import java.io.ByteArrayInputStream
import java.io.ByteArrayOutputStream
import java.io.DataInputStream
import java.io.DataOutputStream
import java.io.EOFException
import java.nio.ByteBuffer
import java.nio.ByteOrder
import org.junit.Assert.*
import org.junit.Test

class RealtimeReuseTest {
    private fun hex(value: String) = value.chunked(2).map { it.toInt(16).toByte() }.toByteArray()
    private val key = ByteArray(32) { it.toByte() }

    @Test fun wireBuffersMatchIndependentLegacyAndButtonVectorsAfterReuse() {
        val snapshot = PhoneSnapshot(Controls(.5f, .25f, 1f), producedUs = 9_000,
            steeringUs = 8_500, sensorUs = 8_900, gyro = true, enabled = true)
        val fixtures = listOf(
            "4452433101010f000b00000000000000160000000000000010270000000000003421000000000000030000000000000000400000000000000040ffff4c040000e80300000000000085511ddcae72bdb3856d521f7f60871f",
            "4452433104014f000b00000000000000160000000000000010270000000000003421000000000000030000000000000000400000000000000040ffff4c040000e803000000000000ac26000000000000a4cb8a40028f1a2bb1af7e28a3cc4ba2")
        for ((index, fixture) in fixtures.withIndex()) {
            val buttons = index == 1
            val encoder = LanWire.InputEncoder(LanWire.PacketMac(key), buttons)
            encoder.bytes.fill(0xa5.toByte())
            encoder.encode(11, 22, 3, snapshot, 10_000, true, false, false, true, 9_900, false)
            assertArrayEquals(hex(fixture), encoder.bytes)
            val original = encoder.bytes.copyOf()
            encoder.encode(11, 23, 3, snapshot, 11_000, false, true, false, true, 9_900, false)
            assertTrue(encoder.bytes.sliceArray(48..59).all { it == 0.toByte() })
            if (buttons) assertTrue(encoder.bytes.sliceArray(72..79).all { it == 0.toByte() })
            assertTrue(LanWire.authentic(encoder.bytes, encoder.bytes.size - 16, key))
            encoder.encode(11, 22, 3, snapshot, 10_000, true, false, false, true, 9_900, false)
            assertArrayEquals(original, encoder.bytes)
        }
    }

    @Test fun feedbackUsesActualOffsetAndLengthAndRejectsWrongKeyAndMalformedFields() {
        val rfc = ByteArray(32) { if (it < 20) 0x0b else 0 }
        val vector = ByteArray(24)
        "Hi There".toByteArray().copyInto(vector)
        val signer = LanWire.PacketMac(rfc)
        signer.sign(vector, 8)
        assertArrayEquals(hex("b0344c61d8db38535ca8afceaf0bf12b"), vector.copyOfRange(8,24))

        val frame = ByteArray(80)
        ByteBuffer.wrap(frame).order(ByteOrder.LITTLE_ENDIAN)
            .putInt(0x31435244).put(1).put(2).putShort(2).putLong(11).putLong(12)
            .putLong(13).putLong(14).putLong(15).putLong(16).putLong(17)
        LanWire.PacketMac(key).sign(frame, 64)
        val scratch = ByteArray(256)
        frame.copyInto(scratch, 9)
        val decoder = LanWire.FeedbackDecoder(scratch, 11, LanWire.PacketMac(key))
        assertFalse(decoder.decode(-1, 80))
        assertFalse(decoder.decode(9, 79))
        assertFalse(decoder.decode(9, 81))
        assertFalse(decoder.decode(9, 256))
        assertFalse(LanWire.FeedbackDecoder(scratch, 12, LanWire.PacketMac(key)).decode(9, 80))
        assertFalse(LanWire.FeedbackDecoder(scratch, 11, LanWire.PacketMac(rfc)).decode(9, 80))
        assertTrue(decoder.decode(9, 80))
        assertEquals(12L, decoder.sequence)
        assertEquals(13L, decoder.echoed)
        assertEquals(14L, decoder.echoedUs)
        assertEquals(17L, decoder.applied)
        scratch[33] = 0
        assertFalse(decoder.decode(9, 80))
        frame.copyInto(scratch, 9)
        assertTrue(decoder.decode(9, 80))
        frame[6] = 64
        LanWire.PacketMac(key).sign(frame, 64)
        frame.copyInto(scratch, 9)
        assertFalse(decoder.decode(9, 80))
    }

    @Test fun historyEvictsRegisteredSendsInOrderAndNeverRetainsTheMutablePlan() {
        val history = SentInputHistory()
        val plan = SendPlan(9, false, false).apply {
            physicalNeutralEligible = false
            postureProof = true
            postureBoundary = 6L
        }
        history.register(2, plan, 33)
        plan.reset(10, true, false)
        history.register(900, plan, 44)
        assertEquals(9L, history.find(2)!!.epoch)
        assertTrue(history.find(2)!!.postureProof)
        assertFalse(history.find(2)!!.physicalNeutralEligible)
        assertEquals(6L, history.find(2)!!.postureBoundary)
        history.register(5, plan, 45)
        history.register(900, plan, 46)
        assertEquals(46L, history.find(900)!!.sentUs)
        for (i in 0 until 125) history.register(1000L + 2L*i, plan, i.toLong())
        assertNotNull(history.find(2))
        assertNull(history.find(1001))
        history.register(1500, plan, 99)
        assertNull(history.find(2))
        assertNotNull(history.find(900))
        history.register(1600, plan, 100)
        assertNull(history.find(900))
        assertNotNull(history.find(5))
        history.clear()
        assertNull(history.find(1600))
        history.register(1600, plan.reset(2, false, false), 101)
        assertEquals(2L, history.find(1600)!!.epoch)
        assertFalse(history.find(1600)!!.postureProof)
    }

    @Test fun gyroProjectionPreservesBothNormalizationSteps() {
        val mailbox = GyroSampleMailbox()
        for ((i, values) in listOf(floatArrayOf(.2f, -.1f, .4f, .8f), floatArrayOf(0f, 0f, 0f, 2f),
            floatArrayOf(-.4f, .3f, .7f, -.25f)).withIndex()) {
            val at = 1_000L + i
            val sample = mailbox.receive(values, at) {}!!
            val baseline = Quaternion(values[0].toDouble(), values[1].toDouble(),
                values[2].toDouble(), values[3].toDouble()).normalized()!!.normalized()!!
            assertEquals(baseline.screenUpX().toBits(), sample.projectionX.toBits())
            assertEquals(baseline.screenUpY().toBits(), sample.projectionY.toBits())
            values.fill(Float.NaN)
            assertEquals(baseline.screenUpX().toBits(), sample.projectionX.toBits())
        }
        assertNull(mailbox.receive(floatArrayOf(0f, 0f, 0f, Float.NaN), 1_004L) {})
        assertNull(mailbox.latest)
    }

    @Test fun renderKeepsDetachedContactsAndReusesUnchangedState() {
        val engine = ControlEngine()
        engine.down(100, Role.STEER, 4f, 6f)
        val single = ControlRenderState.capture(engine, true, 800, 400)
        engine.down(210, Role.PEDALS, 14f, 16f)
        val old = ControlRenderState.capture(engine, true, 800, 400, previous = single)
        assertSame(single.contacts.single(), old.contacts[0])
        assertSame(old, ControlRenderState.capture(engine, true, 800, 400, previous = old))
        engine.move(210, 14f, 0f)
        val next = ControlRenderState.capture(engine, true, 800, 400, previous = old)
        assertNotSame(old, next)
        assertSame(old.contacts[0], next.contacts[0])
        assertEquals(16f, old.contacts[1].y, 0f)
        assertEquals(0f, next.contacts[1].y, 0f)
        engine.up(210)
        val remaining = ControlRenderState.capture(engine, true, 800, 400, previous = next)
        assertSame(old.contacts[0], remaining.contacts.single())
        assertEquals(2, next.contacts.size)
    }

    @Test fun tlsFramesPreserveUtf8ExactLimitAndPartialReadFailures() {
        val text = """{"value":"clé 🔑 \"quoted\""}"""
        val exact = "{\"v\":\"" + "x".repeat(4088) + "\"}"
        val out = object : ByteArrayOutputStream() {
            var writes = 0
            override fun write(b: ByteArray, off: Int, len: Int) {
                writes++
                super.write(b, off, len)
            }
            override fun write(b: Int) = fail("unexpected separate prefix byte")
        }
        val writer = ControlFrames(DataInputStream(ByteArrayInputStream(byteArrayOf())), DataOutputStream(out))
        writer.writeText(exact)
        writer.writeText(text)
        assertEquals(2, out.writes)
        assertThrows(IllegalArgumentException::class.java) { writer.writeText(exact + "x") }
        val bytes = out.toByteArray()
        assertEquals(4096, ByteBuffer.wrap(bytes).getShort(0).toInt())
        assertArrayEquals(text.toByteArray(Charsets.UTF_8), bytes.copyOfRange(4100, bytes.size))
        val fragmented = object : ByteArrayInputStream(bytes) {
            override fun read(target: ByteArray, offset: Int, len: Int) = super.read(target, offset, minOf(3, len))
        }
        val reader = ControlFrames(DataInputStream(fragmented), DataOutputStream(out))
        assertEquals(exact, reader.readText())
        assertEquals(text, reader.readText())
        assertThrows(EOFException::class.java) { reader.readText() }
        val truncated = ControlFrames(DataInputStream(ByteArrayInputStream(byteArrayOf(0, 4, 1))), DataOutputStream(out))
        assertThrows(EOFException::class.java) { truncated.readText() }
    }
}
