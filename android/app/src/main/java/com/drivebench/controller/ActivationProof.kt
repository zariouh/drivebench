package com.drivebench.controller

internal const val NEUTRAL_PROOF_MAX_AGE_US = 150_000L
internal const val FEEDBACK_MAX_AGE_US = 150_000L

internal enum class ResumeBlock {
    NONE, SESSION_UNAVAILABLE, DISCONNECTING, STOP_ACK_PENDING, NOT_PAUSED, HOST_NOT_READY, CLOCK_UNSYNCED,
    FEEDBACK_MISSING, FEEDBACK_EXPIRED, NO_ELIGIBLE_NEUTRAL_ECHO, EPOCH_MISMATCH, NEUTRAL_PROOF_EXPIRED,
    GYRO_NOT_READY
}

internal data class ResumeEvidence(
    val revision: Long = 0,
    val proofSentUs: Long = 0,
    val proofEpoch: Long = 0,
    val proofSequence: Long = 0,
    val feedbackUs: Long = 0,
    val feedbackSequence: Long = 0,
    val echo: Long = 0,
    val echoSentUs: Long = 0,
    val echoEpoch: Long = 0,
    val socketReceiptUs: Long = 0,
    val pcGeneratedUs: Long = 0,
    val pcSentUs: Long = 0,
    val flags: Int = -1,
    val echoResult: FlightReason = FlightReason.NONE,
    val command: LinkCommand = LinkCommand(),
    val ack: Long = 0
) {
    fun proofAge(at: Long) = if (proofSentUs == 0L) -1 else at - proofSentUs
    fun feedbackAge(at: Long) = if (feedbackUs == 0L) -1 else at - feedbackUs
    fun activationCutoffUs() = minOf(proofSentUs + NEUTRAL_PROOF_MAX_AGE_US, feedbackUs + FEEDBACK_MAX_AGE_US) + 1
}

internal fun CockpitConnection.resumeBlock(): ResumeBlock = resumeBlock(view, feedbackFresh, disconnecting, sampledAtUs, evidence)

internal fun resumeBlock(view: LinkView, feedbackFresh: Boolean, disconnecting: Boolean,
    sampledAtUs: Long, evidence: ResumeEvidence): ResumeBlock = when {
    !view.connected -> ResumeBlock.SESSION_UNAVAILABLE
    disconnecting -> ResumeBlock.DISCONNECTING
    view.phase == DrivePhase.STOP_PENDING -> ResumeBlock.STOP_ACK_PENDING
    view.armed || view.phase != DrivePhase.PAUSED -> ResumeBlock.NOT_PAUSED
    !view.releaseConfirmed -> ResumeBlock.STOP_ACK_PENDING
    !view.ready -> ResumeBlock.HOST_NOT_READY
    !view.sync -> ResumeBlock.CLOCK_UNSYNCED
    !feedbackFresh -> if (evidence.feedbackUs == 0L) ResumeBlock.FEEDBACK_MISSING else ResumeBlock.FEEDBACK_EXPIRED
    view.neutralConfirmed -> ResumeBlock.NONE
    evidence.proofSentUs > 0 && evidence.proofEpoch != view.epoch -> ResumeBlock.EPOCH_MISMATCH
    evidence.proofAge(sampledAtUs) > NEUTRAL_PROOF_MAX_AGE_US -> ResumeBlock.NEUTRAL_PROOF_EXPIRED
    else -> ResumeBlock.NO_ELIGIBLE_NEUTRAL_ECHO
}
