package com.drivebench.controller

import java.net.URI
import java.nio.ByteBuffer
import java.nio.ByteOrder
import java.security.MessageDigest
import java.util.Base64
import javax.crypto.Mac
import javax.crypto.spec.SecretKeySpec
import kotlin.math.roundToInt

internal class PairInfo private constructor(val endpoint: PcEndpoint, val pin: String, val token: String,
                                            val transport: ConnectionTransport) {
    override fun toString() = "PairInfo(endpoint=$endpoint, transport=$transport, credentials=[protected])"

    companion object {
        fun parse(text: String): PairInfo {
            require(text.length <= 1024) { "Pairing text is too long" }
            val uri = URI(text.trim())
            require(uri.scheme == "drivebench" && uri.host == "pair" && uri.fragment == null)
            val pairs = (uri.rawQuery ?: "").split('&').map { it.split('=', limit = 2) }
            require(pairs.all { it.size == 2 } && pairs.map { it[0] }.distinct().size == pairs.size)
            val fields = pairs.associate { it[0] to it[1] }
            val usb = fields["link"] == "usb"
            require(fields.keys == setOf("v", "host", "port", "pin", "token") + (if (usb) setOf("link") else emptySet()) && fields["v"] == "1")
            val transport = if (usb) ConnectionTransport.USB else ConnectionTransport.WIFI
            val port = fields.getValue("port").toIntOrNull() ?: throw EndpointValidationException("Use a valid Receiver port")
            val endpoint = PcEndpoint(fields.getValue("host"), port).validated(transport)
            val pin = fields.getValue("pin").lowercase()
            val token = fields.getValue("token")
            requirePairingPin(pin)
            requirePairingToken(token)
            return PairInfo(endpoint, pin, token, transport)
        }
    }
}

enum class DisabledReason { NONE, ENGINE_PAUSED, WINDOW_FOCUS, BACKGROUND, GYRO_UNCALIBRATED }

data class PhoneSnapshot(val controls: Controls = Controls.NEUTRAL, val producedUs: Long = 0,
    val steeringUs: Long = 0, val sensorUs: Long = 0, val gyro: Boolean = false,
    val enabled: Boolean = false, val armGeneration: Long = 0, val sensorReady: Boolean = true, val disabledReason: DisabledReason = DisabledReason.NONE, val recoveryEpoch: Long = 0,
    val contactResets: List<ContactReset> = emptyList(),
    val latencyStamp: AndroidLatencyTrace.Stamp? = null,
    val publicationId: Long = 0, val gyroPoseNeutral: Boolean = false, val gyroAngle: Double = 0.0,
    // Set only by the main publisher before the snapshot is made visible.
    internal var diagnosticPublicationUs: Long = 0, internal var diagnosticSensorNs: Long = 0,
    internal var diagnosticSensorCallbackUs: Long = 0, internal var diagnosticSensorConsumedUs: Long = 0,
    // Local publication identity only. Never serialized.
    internal val movementAuthority: Any? = null)

object LanWire {
    const val INPUT_SIZE = 88
    const val BUTTON_INPUT_SIZE = 96
    const val DIGITAL_INPUT_SIZE = 180

    // Sender-owned wire fields. The input owner supplies the original times.
    internal class DigitalFields {
        var held = 0
        var publishedUs = 0L
        var generation = 0
        val tapsUs = LongArray(14)
        val contacts = IntArray(14)

        fun write(b: ByteBuffer, now: Long, armed: Boolean, enabled: Boolean) {
            val age = now - publishedUs
            val fresh = enabled && publishedUs > 0 && age in 0L until 50_000L
            val levels = if (fresh && armed) held else 0
            require(levels and 0xf3ef == levels)
            b.putShort(levels.toShort())
            b.putShort(if (fresh) age.toShort() else (-1).toShort())
            b.putInt(generation)
            var active = levels
            for (i in tapsUs.indices) {
                val bit = 1 shl (if (i < 10) i else i + 2)
                require(levels and bit == 0 || contacts[i] and 1 != 0)
                val elapsed = now - tapsUs[i]
                val valid = fresh && (armed || i == 4) && tapsUs[i] > 0 && elapsed in 0L until 40_000L
                if (valid) {
                    require(levels and bit == 0)
                    active = active or bit
                }
                b.putShort(if (valid) elapsed.toShort() else (-1).toShort())
            }
            require(active and 3 != 3 && active and 12 != 12)
            for (contact in contacts) b.putInt(contact)
        }
    }
    fun certificateMatches(encoded: ByteArray, pin: String): Boolean {
        if (!pin.matches(Regex("[0-9a-fA-F]{64}"))) return false
        val expected=pin.chunked(2).map { it.toInt(16).toByte() }.toByteArray()
        return MessageDigest.isEqual(MessageDigest.getInstance("SHA-256").digest(encoded),expected)
    }
    const val STATUS_SIZE = 80
    private const val TAG_SIZE = 16

    // One context per direction and authenticated session. doFinal restores the initialized
    // key state per the JCA contract. The provider may still allocate its result internally.
    internal class PacketMac(key: ByteArray) {
        private val mac = Mac.getInstance("HmacSHA256").apply {
            require(key.size == 32)
            init(SecretKeySpec(key, "HmacSHA256"))
        }
        private val digest = ByteArray(32)
        private val computedTag = ByteArray(TAG_SIZE)
        private val receivedTag = ByteArray(TAG_SIZE)

        private fun digest(bytes: ByteArray, offset: Int, prefix: Int) {
            mac.update(bytes, offset, prefix)
            mac.doFinal(digest, 0)
        }

        fun sign(bytes: ByteArray, prefix: Int) {
            val start = if (BuildConfig.ART_ENGINEERING) ArtLabTrace.nowUs() else 0L
            try {
                digest(bytes, 0, prefix)
                digest.copyInto(bytes, prefix, 0, TAG_SIZE)
            } finally { digest.fill(0) }
            if (BuildConfig.ART_ENGINEERING) ArtLabTrace.active?.elapsed(ArtLabTrace.Stage.INPUT_AUTHENTICATION, start)
        }

        fun authentic(bytes: ByteArray, offset: Int, prefix: Int): Boolean {
            try {
                digest(bytes, offset, prefix)
                digest.copyInto(computedTag, endIndex = TAG_SIZE)
                bytes.copyInto(receivedTag, startIndex = offset + prefix, endIndex = offset + prefix + TAG_SIZE)
                return MessageDigest.isEqual(computedTag, receivedTag)
            } finally {
                digest.fill(0)
                computedTag.fill(0)
                receivedTag.fill(0)
            }
        }
    }

    fun sign(bytes: ByteArray, prefix: Int, key: ByteArray) {
        require(key.size == 32 && prefix >= 0 && bytes.size - prefix == TAG_SIZE)
        PacketMac(key).sign(bytes, prefix)
    }

    fun authentic(bytes: ByteArray, prefix: Int, key: ByteArray): Boolean =
        key.size == 32 && prefix >= 0 && bytes.size - prefix == TAG_SIZE && PacketMac(key).authentic(bytes, 0, prefix)

    fun input(session: Long, sequence: Long, epoch: Long, key: ByteArray, snapshot: PhoneSnapshot,
              now: Long, armed: Boolean, stop: Boolean, suspend: Boolean = false,
              buttonProtocol: Boolean = false, interactive: Boolean = false, gameTapUs: Long = 0, postureProof: Boolean = false): ByteArray =
        InputEncoder(PacketMac(key), buttonProtocol).apply {
            encode(session, sequence, epoch, snapshot, now, armed, stop, suspend, interactive, gameTapUs, postureProof)
        }.bytes

    internal class InputEncoder(private val mac: PacketMac, private val buttonProtocol: Boolean,
                                private val digital: DigitalFields? = null) {
        init { require(digital == null || buttonProtocol) }
        val bytes = ByteArray(if (digital != null) DIGITAL_INPUT_SIZE else if (buttonProtocol) BUTTON_INPUT_SIZE else INPUT_SIZE)
        private val b = ByteBuffer.wrap(bytes).order(ByteOrder.LITTLE_ENDIAN)

        fun encode(session: Long, sequence: Long, epoch: Long, snapshot: PhoneSnapshot,
                   now: Long, armed: Boolean, stop: Boolean, suspend: Boolean,
                   interactive: Boolean, gameTapUs: Long, postureProof: Boolean, rateHint: Int = 0) {
            require(session > 0 && sequence > 0 && epoch in 1..0xffff_ffffL)
            val uiAge = (now - snapshot.producedUs).coerceAtLeast(0)
            val sensorAge = if (snapshot.gyro) (now - snapshot.sensorUs).coerceAtLeast(0) else 0
            val healthyUi = snapshot.producedUs > 0 && now >= snapshot.producedUs && uiAge <= 50_000
            val healthySensor = snapshot.sensorReady && snapshot.sensorUs > 0 && now >= snapshot.sensorUs && sensorAge <= 50_000
            var flags = (if (armed) 1 else 0) or (if (healthyUi) 2 else 0) or
                (if (snapshot.gyro && healthySensor) 4 else 0) or (if (snapshot.gyro) 8 else 0) or
                (if (stop) 16 else 0) or (if (suspend) 32 else 0)
            if (buttonProtocol && interactive) flags = flags or 64
            if (postureProof) flags = flags or 128
            val output = if (armed && !stop && !suspend) snapshot.controls else Controls.NEUTRAL
            b.clear()
            b.putInt(0x31435244); b.put(if (digital != null) 5 else if (buttonProtocol) 4 else 1); b.put(1); b.putShort(flags.toShort())
            b.putLong(session); b.putLong(sequence); b.putLong(now)
            b.putLong(if (snapshot.steeringUs in 1..now) snapshot.steeringUs else 1L)
            b.putInt(epoch.toInt())
            b.putInt(if (buttonProtocol && armed && (rateHint == 240 || rateHint == 500)) rateHint else 0)
            b.putShort(axis(output.steering)); b.putShort(0); b.putShort(0); b.putShort(0)
            b.putShort(pedal(output.brake)); b.putShort(pedal(output.throttle))
            b.putInt(sensorAge.coerceAtMost(0xffff_ffffL).toInt()); b.putInt(uiAge.coerceAtMost(0xffff_ffffL).toInt())
            b.putInt(0)
            if (digital != null) {
                require(gameTapUs == 0L) // V5 Menu is tap slot 4.
                digital.write(b, now, armed, interactive && !stop && !suspend && !postureProof)
            } else if (buttonProtocol) b.putLong(if (interactive && !stop && !suspend) gameTapUs else 0L)
            mac.sign(bytes, b.position())
        }
    }

    internal fun changed(a: PhoneSnapshot, b: PhoneSnapshot): Boolean {
        if (a.enabled != b.enabled) return true
        if (!b.enabled) return false
        val x = a.controls
        val y = b.controls
        return axis(x.steering) != axis(y.steering) || pedal(x.brake) != pedal(y.brake) ||
            pedal(x.throttle) != pedal(y.throttle)
    }

    private fun axis(value: Float): Short =
        (if (value.isFinite()) value else 0f).coerceIn(-1f, 1f).times(32767).roundToInt().toShort()

    private fun pedal(value: Float): Short =
        (if (value.isFinite()) value else 0f).coerceIn(0f, 1f).times(65535).roundToInt().toShort()

    data class Feedback(val flags: Int, val sequence: Long, val echoed: Long, val echoedUs: Long,
                        val receivedUs: Long, val sentUs: Long, val applied: Long)

    fun feedback(bytes: ByteArray, session: Long, key: ByteArray): Feedback? {
        if (bytes.size != STATUS_SIZE || key.size != 32) return null
        val reader = FeedbackDecoder(bytes, session, PacketMac(key))
        return if (reader.decode(0, bytes.size)) Feedback(reader.flags, reader.sequence, reader.echoed,
            reader.echoedUs, reader.receivedUs, reader.sentUs, reader.applied) else null
    }

    // Fields belong to the receive worker and are valid only until its next decode.
    internal class FeedbackDecoder(private val bytes: ByteArray, private val session: Long, private val mac: PacketMac) {
        private val b = ByteBuffer.wrap(bytes).order(ByteOrder.LITTLE_ENDIAN)
        var flags = 0
            private set
        var sequence = 0L
            private set
        var echoed = 0L
            private set
        var echoedUs = 0L
            private set
        var receivedUs = 0L
            private set
        var sentUs = 0L
            private set
        var applied = 0L
            private set

        fun decode(offset: Int, length: Int): Boolean {
            if (length != STATUS_SIZE || offset < 0 || offset > bytes.size - length) return false
            if (b.getInt(offset) != 0x31435244 || b.get(offset + 4) != 1.toByte() ||
                b.get(offset + 5) != 2.toByte() || !mac.authentic(bytes, offset, STATUS_SIZE - TAG_SIZE)) return false
            flags = b.getShort(offset + 6).toInt() and 65535
            if (flags and 63 != flags || b.getLong(offset + 8) != session) return false
            sequence = b.getLong(offset + 16)
            echoed = b.getLong(offset + 24)
            echoedUs = b.getLong(offset + 32)
            receivedUs = b.getLong(offset + 40)
            sentUs = b.getLong(offset + 48)
            applied = b.getLong(offset + 56)
            return sequence > 0 && echoed > 0 && echoedUs > 0 && receivedUs > 0 && sentUs >= receivedUs && applied >= 0
        }
    }
}
