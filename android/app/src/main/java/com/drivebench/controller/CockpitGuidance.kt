package com.drivebench.controller

internal enum class HudState { HIDDEN, OTHER, TAP_RESUME, WAITING_NEUTRAL, WAITING_PC, NEEDS_CENTER }
internal data class CockpitNotice(val text: String, val warning: Boolean = false, val state: HudState = HudState.OTHER)

/** Presentation only. The caller supplies live control state and an independent UI clock. */
internal class CockpitHud {
    private var centeredUntilMs = 0L
    private var gyroTipShown = false
    private var gyroTipUntilMs = 0L
    private var retryCenterUntilMs = 0L
    private var pairingErrorUntilMs = 0L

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
        connection: LinkView, presentation: ConnectionPolicy.Presentation, paused: Boolean,
        pauseReason: String?, gyroMode: Boolean, sensorAvailable: Boolean, calibrated: Boolean,
        throttleNeedsNeutral: Boolean, nowMs: Long, cockpitVisible: Boolean = true
    ): CockpitNotice? {
        val gyroAvailable = gyroMode && sensorAvailable
        if (!gyroAvailable || !calibrated) centeredUntilMs = 0
        if (!gyroAvailable || calibrated || !cockpitVisible) retryCenterUntilMs = 0
        if (!connection.offlinePractice) pairingErrorUntilMs = 0

        val persistent = when {
            connection.stage == LinkStage.FAILED ->
                CockpitNotice("PC link unavailable · Tap Connect", warning = true)
            connection.phase == DrivePhase.RECOVERING ->
                CockpitNotice("Inputs neutral · Keep controlling", warning = true)
            connection.phase == DrivePhase.DRIVING &&
                (connection.feedbackDelayed || presentation.badge == ConnectionPolicy.Badge.FEEDBACK_DELAYED) ->
                CockpitNotice("PC feedback delayed · Keep driving", warning = true)
            connection.phase == DrivePhase.DRIVING && (!connection.sync || !connection.ready) ->
                CockpitNotice("PC input channel unavailable", warning = true)
            gyroMode && !sensorAvailable ->
                CockpitNotice("Motion sensor unavailable · Use Touch steering", warning = true)
            gyroAvailable && throttleNeedsNeutral ->
                CockpitNotice("Return throttle to its starting dot", warning = true)
            !connection.connected && !connection.offlinePractice ->
                CockpitNotice(presentation.message)
            connection.connected && connection.phase == DrivePhase.ARM_PENDING ->
                CockpitNotice("Arming · Keep controls neutral")
            connection.connected && (paused || !connection.phase.hasIntent) ->
                pauseNotice(connection, presentation, pauseReason, gyroAvailable && !calibrated)
            nowMs < pairingErrorUntilMs ->
                CockpitNotice("Invalid pairing text · Try again", warning = true)
            gyroAvailable && !calibrated ->
                CockpitNotice(if (nowMs < retryCenterUntilMs) "Hold still · Tap the center icon"
                    else "Hold naturally · Tap the center icon")
            else -> null
        }
        if (persistent != null || !cockpitVisible) {
            // A shown tip expires on preemption, including when Control Center covers the cockpit.
            gyroTipUntilMs = 0
            return persistent
        }
        if (!gyroAvailable) return null

        // The first-use tip becomes eligible after the brief confirmation and after Resume.
        if (nowMs >= centeredUntilMs && !gyroTipShown) {
            gyroTipShown = true
            gyroTipUntilMs = nowMs + 4_000
        }
        return when {
            nowMs < gyroTipUntilMs -> CockpitNotice("Turn your phone like a steering wheel")
            nowMs < centeredUntilMs -> CockpitNotice("Gyro centered")
            else -> null
        }
    }

    private fun pauseNotice(
        connection: LinkView, presentation: ConnectionPolicy.Presentation,
        reason: String?, needsCenter: Boolean
    ): CockpitNotice {
        val state = when {
            !connection.releaseConfirmed || presentation.badge == ConnectionPolicy.Badge.SYNCING ->
                HudState.WAITING_PC
            needsCenter -> HudState.NEEDS_CENTER
            presentation.enabled && presentation.action == "RESUME" -> HudState.TAP_RESUME
            else -> HudState.WAITING_NEUTRAL
        }
        val next = when (state) {
            HudState.NEEDS_CENTER -> "Tap the center icon"
            HudState.WAITING_PC -> "Waiting for PC"
            // The pause remains true across short proof gaps. The Resume control alone shows eligibility.
            else -> "Keep controls neutral"
        }
        // Diagnostic timing and receiver suffixes stay in the existing reports.
        val cause = (reason ?: connection.reason.takeIf { !connection.sync || !connection.ready })
            ?.removePrefix("PC: ")?.substringBefore(';')
            ?.substringBefore(" (")?.substringBefore(" — ")?.substringBefore(" · ")
            ?.trim()?.takeIf { it.isNotEmpty() }
        val shortCause = when {
            cause == null -> "Paused"
            cause.length <= 36 -> "Paused: $cause"
            else -> "Paused: ${cause.take(35).trimEnd()}…"
        }
        val warning = reason != null && (reason.startsWith("PC: ") ||
            safetyPauses.any { reason.startsWith(it.message) })
        return CockpitNotice("$shortCause · $next", warning, state)
    }

    private companion object {
        val safetyPauses = listOf(PauseCause.UI_DELAY, PauseCause.GYRO_DELAY, PauseCause.FEEDBACK_DELAY,
            PauseCause.RECOVERY_TIMEOUT, PauseCause.INPUT_DISABLED, PauseCause.DISPLAY_UNAVAILABLE)
    }
}
