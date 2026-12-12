package com.drivebench.controller
import java.net.DatagramPacket

internal class ReplayEncoder(private val session: Long, key: ByteArray) {
    private val neutral = PhoneSnapshot()
    private val encoder = LanWire.InputEncoder(LanWire.PacketMac(key),true)
    private val packet = DatagramPacket(encoder.bytes,encoder.bytes.size)
    private val scratch = SendPlan(0,false,false)
    fun plan(state: SessionCoordinator,p: PhoneSnapshot, at: Long) = state.planInto(scratch,p,at,state.lastFeedbackUs)
    fun encode(seq: Long, p: SendPlan, snapshot: PhoneSnapshot, at: Long): DatagramPacket {
        encoder.encode(session,seq,p.epoch,if (p.withoutInput) neutral else snapshot,at,
            p.armed,p.stop,p.suspend,p.buttonInteractive,p.gameTapUs,p.postureProof)
        return packet
    }
}
internal class ReplayFeedback(private val session: Long, key: ByteArray) {
    private val mac = LanWire.PacketMac(key)
    private var row: LanWire.FeedbackDecoder? = null
    val sequence get() = row!!.sequence
    val echoed get() = row!!.echoed
    val flags get() = row!!.flags
    val echoedUs get() = row!!.echoedUs
    val receivedUs get() = row!!.receivedUs
    val sentUs get() = row!!.sentUs
    fun decode(bytes: ByteArray, offset: Int, length: Int): Boolean {
        val storage = row ?: LanWire.FeedbackDecoder(bytes,session,mac).also { row = it }
        return storage.decode(offset,length)
    }
}
