package com.drivebench.controller
import java.net.DatagramPacket

internal class ReplayEncoder(private val session: Long, private val key: ByteArray) {
    private val neutral = PhoneSnapshot()
    private val packet = DatagramPacket(ByteArray(0),0)
    fun plan(state: SessionCoordinator,p: PhoneSnapshot, at: Long) = state.plan(p,at,state.lastFeedbackUs)
    fun encode(seq: Long, p: SendPlan, snapshot: PhoneSnapshot, at: Long): DatagramPacket {
        packet.setData(LanWire.input(session,seq,p.epoch,key,if (p.withoutInput) neutral else snapshot,at,
            p.armed,p.stop,p.suspend,true,p.buttonInteractive,p.gameTapUs,p.postureProof))
        return packet
    }
}
internal class ReplayFeedback(private val session: Long, private val key: ByteArray) {
    private var row: LanWire.Feedback? = null
    val sequence get() = row!!.sequence
    val echoed get() = row!!.echoed
    val flags get() = row!!.flags
    val echoedUs get() = row!!.echoedUs
    val receivedUs get() = row!!.receivedUs
    val sentUs get() = row!!.sentUs
    fun decode(bytes: ByteArray, offset: Int, length: Int): Boolean {
        row = LanWire.feedback(bytes.copyOfRange(offset,offset+length),session,key)
        return row != null
    }
}
