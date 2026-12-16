package com.drivebench.controller

enum class LinkStage { DISCONNECTED, FINDING_WIFI, CONNECTING, SECURING, APPROVAL, SYNCHRONIZING, READY, DRIVING, FAILED, RECEIVER_CLOSED }

data class LinkView(val connected: Boolean = false, val armed: Boolean = false, val ready: Boolean = false,
    val sync: Boolean = false, val epoch: Long = 1, val armGeneration: Long = 0,
    val reason: String = "Tap Connect to pair with your PC", val real: Boolean = false,
    val stage: LinkStage = LinkStage.DISCONNECTED, val phase: DrivePhase = DrivePhase.PAUSED,
    val releaseConfirmed: Boolean = false, val neutralConfirmed: Boolean = false, val feedbackDelayed: Boolean = false,
    val posturePending: Boolean = false, val postureGrant: Boolean = false,
    internal val movementAuthority: Any? = null) {
    val offlinePractice get() = !connected && phase == DrivePhase.PAUSED &&
        (stage == LinkStage.DISCONNECTED || stage == LinkStage.FAILED || stage == LinkStage.RECEIVER_CLOSED)
}

internal data class CockpitConnection(val view: LinkView, val feedbackFresh: Boolean, val disconnecting: Boolean = false,
    val session: Long = 0, val sampledAtUs: Long = 0, val evidence: ResumeEvidence = ResumeEvidence(),
    val pauseReason: String? = null, val inputBlock: ResumeBlock = ResumeBlock.NONE) {
}

data class Ipv4Prefix(val address: String, val length: Int) {
    fun matches(target: String): Boolean {
        val local=Ipv4.number(address) ?: return false
        val remote=Ipv4.number(target) ?: return false
        if(length !in 0..32) return false
        val mask=if(length==0) 0L else (0xffff_ffffL shl (32-length)) and 0xffff_ffffL
        return (local and mask) == (remote and mask)
    }
}

object Ipv4 {
    fun number(address: String): Long? {
        var result = 0L
        var octet = 0
        var digits = 0
        var separators = 0
        for (character in address) {
            if (character == '.') {
                if (digits == 0 || separators == 3) return null
                result = (result shl 8) or octet.toLong()
                separators++
                octet = 0
                digits = 0
            } else {
                if (character !in '0'..'9' || digits == 3 || digits > 0 && octet == 0) return null
                octet = octet * 10 + (character - '0')
                if (octet > 255) return null
                digits++
            }
        }
        if (separators != 3 || digits == 0) return null
        return (result shl 8) or octet.toLong()
    }
}

data class WifiCandidate<T>(val network: T, val wifi: Boolean, val vpn: Boolean = false,
    val default: Boolean = false, val prefixes: List<Ipv4Prefix> = emptyList())

/** Internet validation/default routing are not requirements for a local Wi-Fi controller. */
object WifiSelection {
    fun <T> choose(candidates: List<WifiCandidate<T>>, pc: String): T? = candidates
        .filter { it.wifi && !it.vpn }
        .maxWithOrNull(compareBy<WifiCandidate<T>> { candidate ->
            candidate.prefixes.filter { it.matches(pc) }.maxOfOrNull { it.length } ?: -1
        }.thenBy { if(it.default) 1 else 0 })?.network
}

object ConnectionPolicy {
    const val PRACTICE_NOTICE = "No controls sent to a PC"
    enum class Badge {
        OFFLINE, LINK_ISSUE, CONNECTING, VERIFYING, AWAITING_PC, SYNCING,
        CONNECTED, DRY_RUN, RECOVERING, FEEDBACK_DELAYED
    }

    internal fun receiverClosed(terminal: Boolean, armed: Boolean, recovering: Boolean, cause: String?) =
        terminal && !armed && !recovering && cause == "receiverClosing"

    fun canArm(view: LinkView, feedbackFresh: Boolean) = view.connected && !view.armed && view.ready && view.sync && feedbackFresh &&
        view.phase==DrivePhase.PAUSED && view.releaseConfirmed && view.neutralConfirmed
    private fun badge(view: LinkView, feedbackFresh: Boolean): Badge = when {
        view.offlinePractice -> if (view.stage == LinkStage.FAILED) Badge.LINK_ISSUE else Badge.OFFLINE
        !view.connected -> when (view.stage) {
            LinkStage.SECURING -> Badge.VERIFYING
            LinkStage.APPROVAL -> Badge.AWAITING_PC
            else -> Badge.CONNECTING
        }
        view.phase == DrivePhase.RECOVERING -> Badge.RECOVERING
        !feedbackFresh && view.phase == DrivePhase.DRIVING -> Badge.FEEDBACK_DELAYED
        view.phase != DrivePhase.DRIVING || !view.sync || !view.ready || !feedbackFresh -> Badge.SYNCING
        view.real -> Badge.CONNECTED
        else -> Badge.DRY_RUN
    }
    data class Presentation(val badge: Badge, val message: String)
    fun present(view: LinkView, feedbackFresh: Boolean, disconnecting: Boolean = false,
                previous: Presentation? = null): Presentation {
        val message = when {
            view.stage == LinkStage.FAILED || view.stage == LinkStage.RECEIVER_CLOSED -> view.reason
            view.offlinePractice -> PRACTICE_NOTICE
            !view.connected -> view.reason
            disconnecting -> "Releasing controls · disconnecting"
            view.phase == DrivePhase.RECOVERING -> "Recovering · output neutral"
            view.phase == DrivePhase.DRIVING -> view.reason
            view.phase == DrivePhase.ARM_PENDING -> "Preparing controls · waiting for PC"
            !view.sync || !view.ready || view.phase == DrivePhase.STOP_PENDING -> view.reason
            !feedbackFresh -> "Paired · waiting for the PC input channel"
            else -> "Preparing controls"
        }
        val badge = badge(view, feedbackFresh && !disconnecting)
        return if (previous?.badge == badge && previous.message == message) previous else Presentation(badge, message)
    }
}
