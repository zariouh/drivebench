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

data class PhoneSnapshot(val controls: Controls = Controls(), val producedUs: Long = 0,
    val steeringUs: Long = 0, val sensorUs: Long = 0, val gyro: Boolean = false,
    val enabled: Boolean = false, val armGeneration: Long = 0, val sensorReady: Boolean = true, val disabledReason: DisabledReason = DisabledReason.NONE, val recoveryEpoch: Long = 0,
    val contactResets: List<ContactReset> = emptyList(),
    val latencyStamp: AndroidLatencyTrace.Stamp? = null,
    val publicationId: Long = 0, val gyroPoseNeutral: Boolean = false, val gyroAngle: Double = 0.0,
    // Set only by the main publisher before the snapshot is made visible.
    internal var diagnosticPublicationUs: Long = 0, internal var diagnosticSensorNs: Long = 0,
    internal var diagnosticSensorCallbackUs: Long = 0, internal var diagnosticSensorConsumedUs: Long = 0)

object LanWire {
    const val INPUT_SIZE = 88
    const val BUTTON_INPUT_SIZE = 96
    fun certificateMatches(encoded: ByteArray, pin: String): Boolean {
        if (!pin.matches(Regex("[0-9a-fA-F]{64}"))) return false
        val expected=pin.chunked(2).map { it.toInt(16).toByte() }.toByteArray()
        return MessageDigest.isEqual(MessageDigest.getInstance("SHA-256").digest(encoded),expected)
    }
    fun sign(bytes: ByteArray, prefix: Int, key: ByteArray) {
        require(key.size == 32 && bytes.size == prefix + 16)
        val start = if (BuildConfig.ART_ENGINEERING) ArtLabTrace.nowUs() else 0L
        val mac = Mac.getInstance("HmacSHA256"); mac.init(SecretKeySpec(key, "HmacSHA256"))
        if (BuildConfig.ART_ENGINEERING) ArtLabTrace.active?.elapsed(ArtLabTrace.Stage.INPUT_MAC_SETUP, start)
        mac.update(bytes, 0, prefix); mac.doFinal().copyInto(bytes, prefix, 0, 16)
        if (BuildConfig.ART_ENGINEERING) ArtLabTrace.active?.elapsed(ArtLabTrace.Stage.INPUT_AUTHENTICATION, start)
    }
    fun authentic(bytes: ByteArray, prefix: Int, key: ByteArray): Boolean {
        if (key.size != 32 || bytes.size != prefix + 16) return false
        val mac = Mac.getInstance("HmacSHA256"); mac.init(SecretKeySpec(key,"HmacSHA256")); mac.update(bytes,0,prefix)
        return MessageDigest.isEqual(mac.doFinal().copyOf(16), bytes.copyOfRange(prefix,bytes.size))
    }
    fun input(session: Long, sequence: Long, epoch: Long, key: ByteArray, snapshot: PhoneSnapshot,
              now: Long, armed: Boolean, stop: Boolean, suspend: Boolean = false,
              buttonProtocol: Boolean = false, interactive: Boolean = false, gameTapUs: Long = 0, postureProof: Boolean = false): ByteArray {
        require(session > 0 && sequence > 0 && epoch in 1..0xffff_ffffL)
        val uiAge = (now-snapshot.producedUs).coerceAtLeast(0)
        val sensorAge = if (snapshot.gyro) (now-snapshot.sensorUs).coerceAtLeast(0) else 0
        val healthyUi = snapshot.producedUs > 0 && now >= snapshot.producedUs && uiAge <= 50_000
        val healthySensor = snapshot.sensorReady && snapshot.sensorUs > 0 && now >= snapshot.sensorUs && sensorAge <= 50_000
        var flags = (if (armed) 1 else 0) or (if (healthyUi) 2 else 0) or
            (if (snapshot.gyro && healthySensor) 4 else 0) or (if (snapshot.gyro) 8 else 0) or (if (stop) 16 else 0) or (if (suspend) 32 else 0)
        if (buttonProtocol && interactive) flags = flags or 64
        if (postureProof) flags = flags or 128
        val output = if (armed && !stop && !suspend) snapshot.controls else Controls()
        fun axis(value: Float): Short = (value.takeIf { it.isFinite() } ?: 0f).coerceIn(-1f,1f).times(32767).roundToInt().toShort()
        fun pedal(value: Float): Short = (value.takeIf { it.isFinite() } ?: 0f).coerceIn(0f,1f).times(65535).roundToInt().toShort()
        val b = ByteBuffer.allocate(if (buttonProtocol) BUTTON_INPUT_SIZE else INPUT_SIZE).order(ByteOrder.LITTLE_ENDIAN)
        b.put(byteArrayOf(0x44,0x52,0x43,0x31)); b.put(if (buttonProtocol) 4 else 1); b.put(1); b.putShort(flags.toShort())
        b.putLong(session); b.putLong(sequence); b.putLong(now)
        b.putLong(snapshot.steeringUs.takeIf { it in 1..now } ?: 1); b.putInt(epoch.toInt()); b.putInt(0)
        b.putShort(axis(output.steering)); b.putShort(0); b.putShort(0); b.putShort(0)
        b.putShort(pedal(output.brake)); b.putShort(pedal(output.throttle))
        b.putInt(sensorAge.coerceAtMost(0xffff_ffffL).toInt()); b.putInt(uiAge.coerceAtMost(0xffff_ffffL).toInt()); b.putInt(0)
        if (buttonProtocol) b.putLong(if (interactive && !stop && !suspend) gameTapUs else 0)
        return b.array().also { sign(it,it.size-16,key) }
    }
    data class Feedback(val flags: Int, val sequence: Long, val echoed: Long, val echoedUs: Long,
                        val receivedUs: Long, val sentUs: Long, val applied: Long)
    fun feedback(bytes: ByteArray, session: Long, key: ByteArray): Feedback? {
        if (bytes.size != 80 || !bytes.copyOfRange(0,4).contentEquals(byteArrayOf(0x44,0x52,0x43,0x31)) ||
            bytes[4] != 1.toByte() || bytes[5] != 2.toByte() || !authentic(bytes,64,key)) return null
        val b=ByteBuffer.wrap(bytes).order(ByteOrder.LITTLE_ENDIAN); val flags=b.getShort(6).toInt() and 65535
        if (flags and 63 != flags || b.getLong(8) != session) return null
        val f=Feedback(flags,b.getLong(16),b.getLong(24),b.getLong(32),b.getLong(40),b.getLong(48),b.getLong(56))
        return f.takeIf { it.sequence>0 && it.echoed>0 && it.echoedUs>0 && it.receivedUs>0 && it.sentUs>=it.receivedUs && it.applied>=0 }
    }
}
