package com.drivebench.controller

internal enum class HudState { HIDDEN, OTHER, WAITING_NEUTRAL, WAITING_PC, NEEDS_CENTER, FEEDBACK_DELAY }
internal data class CockpitNotice(val text: String, val warning: Boolean = false, val state: HudState = HudState.OTHER)

/** Presentation only. The caller supplies live control state and an independent UI clock. */
internal class CockpitHud {
    private var centeredUntilMs = 0L
    private var gyroTipShown = false
    private var gyroTipUntilMs = 0L
    private var retryCenterUntilMs = 0L
    private var pairingErrorUntilMs = 0L

    private var lastNotice: CockpitNotice? = null
    private fun notice(text: String, warning: Boolean = false, state: HudState = HudState.OTHER): CockpitNotice {
        val previous = lastNotice
        if (previous?.text == text && previous.warning == warning && previous.state == state) return previous
        return CockpitNotice(text, warning, state).also { lastNotice = it }
    }

    private var lastPause: CockpitNotice? = null
    private var lastPauseReason: String? = null
    private var lastPauseNeedsCenter = false
    private var lastPauseBlock = ResumeBlock.NONE

    fun centered(nowMs: Long) {
        centeredUntilMs = nowMs + 1_500
        gyroTipUntilMs = 0
        retryCenterUntilMs = 0
    }

    fun centerFailed(nowMs: Long) {
        centeredUntilMs = 0
        retryCenterUntilMs = nowMs + 3_000
    }

    fun pairingRejected(nowMs: Long) {
        pairingErrorUntilMs = nowMs + 3_000
    }

    fun select(
        connection: LinkView, presentation: ConnectionPolicy.Presentation,
        pauseReason: String?, gyroMode: Boolean, sensorAvailable: Boolean, calibrated: Boolean,
        throttleNeedsNeutral: Boolean, nowMs: Long, cockpitVisible: Boolean = true,
        activationBlock: ResumeBlock, gyroNeedsUpright: Boolean = false
    ): CockpitNotice? {
        val gyroAvailable = gyroMode && sensorAvailable
        if (!gyroAvailable || !calibrated) centeredUntilMs = 0
        if (!gyroAvailable || calibrated || !cockpitVisible) retryCenterUntilMs = 0
        if (!connection.offlinePractice) pairingErrorUntilMs = 0

        val persistent = when {
            connection.stage == LinkStage.RECEIVER_CLOSED -> notice(presentation.message)
            connection.stage == LinkStage.FAILED ->
                notice(presentation.message, warning = true)
            gyroAvailable && gyroNeedsUpright -> notice(
                if (calibrated) "Hold phone more upright to steer" else "Hold phone more upright · Tap Center", warning = true)
            connection.phase == DrivePhase.RECOVERING ->
                notice("Inputs neutral · Keep controlling", warning = true)
            connection.phase == DrivePhase.DRIVING &&
                (connection.feedbackDelayed || presentation.badge == ConnectionPolicy.Badge.FEEDBACK_DELAYED) ->
                notice("PC feedback delayed · Keep driving", warning = true, state = HudState.FEEDBACK_DELAY)
            connection.phase == DrivePhase.DRIVING && (!connection.sync || !connection.ready) ->
                notice("PC input channel unavailable", warning = true)
            gyroMode && !sensorAvailable ->
                notice("Motion sensor unavailable · Use Touch steering", warning = true)
            gyroAvailable && throttleNeedsNeutral ->
                notice("Return throttle to its starting dot", warning = true)
            !connection.connected && !connection.offlinePractice ->
                notice(presentation.message)
            connection.posturePending || connection.connected && connection.phase == DrivePhase.ARM_PENDING ->
                notice("Preparing controls · waiting for PC")
            connection.connected && connection.phase != DrivePhase.DRIVING ->
                pauseNotice(pauseReason, gyroAvailable && !calibrated, activationBlock)
            nowMs < pairingErrorUntilMs ->
                notice("Invalid pairing text · Try again", warning = true)
            gyroAvailable && !calibrated ->
                notice(if (nowMs < retryCenterUntilMs) "Hold still · Tap the center icon"
                    else "Hold naturally · Tap the center icon")
            else -> null
        }
        if (persistent != null || !cockpitVisible) {
            // A shown tip expires on preemption, including when Control Center covers the cockpit.
            gyroTipUntilMs = 0
            return persistent
        }
        if (!gyroAvailable) return null

        // The first-use tip becomes eligible after the brief confirmation and activation.
        if (nowMs >= centeredUntilMs && !gyroTipShown) {
            gyroTipShown = true
            gyroTipUntilMs = nowMs + 4_000
        }
        return when {
            nowMs < gyroTipUntilMs -> notice("Turn your phone like a steering wheel")
            nowMs < centeredUntilMs -> notice("Gyro centered")
            else -> null
        }
    }

    private fun pauseNotice(
        reason: String?, needsCenter: Boolean, block: ResumeBlock
    ): CockpitNotice {
        val previous = lastPause
        if (previous != null && lastPauseReason == reason && lastPauseNeedsCenter == needsCenter && lastPauseBlock == block)
            return previous
        val (next, state) = when {
            needsCenter || block == ResumeBlock.GYRO_NOT_READY -> "Tap the center icon" to HudState.NEEDS_CENTER
            else -> when (block) {
                ResumeBlock.STOP_ACK_PENDING -> "Waiting for PC to release controls" to HudState.WAITING_PC
                ResumeBlock.HOST_NOT_READY -> "Waiting for PC controller output" to HudState.WAITING_PC
                ResumeBlock.CLOCK_UNSYNCED -> "Synchronizing with PC" to HudState.WAITING_PC
                ResumeBlock.FEEDBACK_MISSING, ResumeBlock.FEEDBACK_EXPIRED ->
                    "Waiting for PC input feedback" to HudState.WAITING_PC
                ResumeBlock.NO_ELIGIBLE_NEUTRAL_ECHO, ResumeBlock.EPOCH_MISMATCH, ResumeBlock.NEUTRAL_PROOF_EXPIRED ->
                    "Waiting for PC to confirm neutral input" to HudState.WAITING_PC
                ResumeBlock.GYRO_SAMPLE_STALE -> "Waiting for a fresh motion sample" to HudState.OTHER
                ResumeBlock.INPUT_NOT_NEUTRAL -> "Keep controls neutral" to HudState.WAITING_NEUTRAL
                ResumeBlock.DISCONNECTING -> "Disconnecting" to HudState.OTHER
                else -> "Preparing controls" to HudState.OTHER
            }
        }
        // Diagnostic timing and receiver suffixes stay in the existing reports.
        val cause = reason
            ?.removePrefix("PC: ")?.substringBefore(';')
            ?.substringBefore(" (")?.substringBefore(" — ")?.substringBefore(" · ")
            ?.trim()?.takeIf { it.isNotEmpty() }
        val warning = reason != null && (reason.startsWith("PC: ") ||
            safetyPauses.any { reason.startsWith(it.message) })
        lastPauseReason = reason
        lastPauseNeedsCenter = needsCenter
        lastPauseBlock = block
        return notice(if (cause == null || cause == next) next else "$cause · $next", warning, state).also { lastPause = it }
    }

    private companion object {
        val safetyPauses = listOf(PauseCause.UI_DELAY, PauseCause.GYRO_DELAY, PauseCause.FEEDBACK_DELAY,
            PauseCause.RECOVERY_TIMEOUT, PauseCause.INPUT_DISABLED, PauseCause.DISPLAY_UNAVAILABLE,
            PauseCause.GYRO_REFERENCE_FLAT, PauseCause.GYRO_MEASUREMENT_INVALID, PauseCause.GYRO_DISPLAY_ROTATION)
    }
}
