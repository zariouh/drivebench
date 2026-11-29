package com.drivebench.controller

import org.junit.Assert.*
import org.junit.Test

class CockpitGuidanceTest {
    private val hud = CockpitHud()
    private val offline = LinkView()
    private val driving = LinkView(connected = true, armed = true, ready = true, sync = true,
        stage = LinkStage.DRIVING, phase = DrivePhase.DRIVING, real = true)
    private val stopped = driving.copy(armed = false, phase = DrivePhase.PAUSED,
        releaseConfirmed = true, neutralConfirmed = true)

    @Test fun touchPracticeAndNormalDrivingLeaveTheHudEmpty() {
        assertNull(notice(offline))
        assertNull(notice(driving))
    }

    @Test fun calibrationInstructionsRequireActualUncalibratedGyro() {
        assertNull(notice())
        assertEquals("Hold naturally · Tap the center icon", notice(gyro = true)?.text)
        hud.centerFailed(0)
        assertEquals("Hold still · Tap the center icon", notice(gyro = true)?.text)
        assertEquals("Hold naturally · Tap the center icon", notice(gyro = true, now = 3_000)?.text)
        hud.centerFailed(3_010)
        assertNull(notice())
        assertEquals("Hold naturally · Tap the center icon", notice(gyro = true)?.text)
    }

    @Test fun confirmationAndTipExpireAndASecondCenterDoesNotRestartTheTip() {
        hud.centered(100)
        assertEquals("Gyro centered", notice(gyro = true, calibrated = true, now = 1_599)?.text)
        assertEquals("Turn your phone like a steering wheel", notice(gyro = true, calibrated = true, now = 1_600)?.text)
        assertNull(notice(gyro = true, calibrated = true, now = 5_600))
        hud.centered(6_000)
        assertEquals("Gyro centered", notice(gyro = true, calibrated = true, now = 6_001)?.text)
        assertNull(notice(gyro = true, calibrated = true, now = 7_500))
    }

    @Test fun settingsPauseSupersedesConfirmationAndShowsOnlyTheAvailableAction() {
        val cause = PauseCause.SETTINGS.message
        val releasing = stopped.copy(phase = DrivePhase.STOP_PENDING, releaseConfirmed = false)
        hud.centered(10)
        assertEquals("Paused: Control settings opened · Waiting for PC",
            notice(releasing, paused = true, reason = cause, gyro = true, calibrated = true, now = 11)?.text)
        assertEquals("Paused: Control settings opened · Tap the center icon",
            notice(stopped, paused = true, reason = cause, gyro = true)?.text)
        assertEquals("Paused: Control settings opened · Keep controls neutral",
            notice(stopped, paused = true, reason = cause, gyro = true, calibrated = true, now = 1_600)?.text)
    }

    @Test fun manualStopKeepsItsReasonThroughNeutralAndResumeAcknowledgement() {
        val cause = PauseCause.STOP_BUTTON.message
        assertEquals("Paused: Stop button pressed · Keep controls neutral",
            notice(stopped.copy(neutralConfirmed = false), paused = true, reason = cause)?.text)
        assertEquals("Paused: Stop button pressed · Keep controls neutral", notice(stopped, paused = true, reason = cause)?.text)
        assertEquals("Arming · Keep controls neutral",
            notice(stopped.copy(phase = DrivePhase.ARM_PENDING), reason = cause)?.text)
        assertNull(notice(driving, reason = cause))
    }

    @Test fun recoveryAndFeedbackOverrideGyroAndClearWithoutAnOldTip() {
        assertEquals("Turn your phone like a steering wheel", notice(driving, gyro = true, calibrated = true)?.text)
        val recovery = driving.copy(phase = DrivePhase.RECOVERING)
        assertEquals(CockpitNotice("Inputs neutral · Keep controlling", warning = true),
            notice(recovery, gyro = true, calibrated = true, now = 100))
        assertNull(notice(driving, gyro = true, calibrated = true, now = 150))
        assertEquals(CockpitNotice("PC feedback delayed · Keep driving", warning = true),
            notice(driving, gyro = true, feedbackFresh = false, now = 160))
        assertEquals("Hold naturally · Tap the center icon", notice(driving, gyro = true, now = 180)?.text)
    }

    @Test fun safetyFaultsWinAndDiagnosticsStayOutOfHudCopy() {
        val failure = offline.copy(stage = LinkStage.FAILED, reason = "TCP_CONNECT: IOException: verbose exception")
        assertEquals(CockpitNotice("PC link unavailable · Tap Connect", warning = true),
            notice(failure, gyro = true, needsNeutral = true))
        assertEquals(CockpitNotice("Return throttle to its starting dot", warning = true),
            notice(driving, gyro = true, calibrated = true, needsNeutral = true))
        assertEquals(CockpitNotice("Motion sensor unavailable · Use Touch steering", warning = true),
            notice(offline, gyro = true, sensor = false))
        assertEquals(CockpitNotice("Paused: Interruption lasted too long · Keep controls neutral", warning = true, state = HudState.TAP_RESUME),
            notice(stopped, paused = true, reason = "PC: Interruption lasted too long — tap Resume; udp=48ms"))
        assertEquals(CockpitNotice("Paused: Phone input update was delayed · Keep controls neutral", warning = true, state = HudState.TAP_RESUME),
            notice(stopped, paused = true, reason = "${PauseCause.UI_DELAY.message} (update age 68 ms)"))
    }

    @Test fun anExpiredOrInvalidatedConfirmationCannotReturn() {
        hud.centered(100)
        assertNotNull(notice(driving.copy(phase = DrivePhase.RECOVERING), gyro = true, calibrated = true, now = 110))
        assertEquals("Turn your phone like a steering wheel", notice(driving, gyro = true, calibrated = true, now = 1_700)?.text)
        hud.centered(2_000)
        assertNotNull(notice(offline, gyro = true, now = 2_020))
        assertNull(notice(offline, gyro = true, calibrated = true, now = 2_025))
    }

    @Test fun modalTimeDoesNotStartOrReplayTheFirstUseTip() {
        assertNull(notice(gyro = true, calibrated = true, visible = false))
        assertEquals("Turn your phone like a steering wheel", notice(gyro = true, calibrated = true, now = 2_000)?.text)
        assertNull(notice(gyro = true, calibrated = true, now = 2_100, visible = false))
        assertNull(notice(gyro = true, calibrated = true, now = 2_200))
    }

    @Test fun setupAndPairingFeedbackAreBoundToTheExistingLinkState() {
        val approval = offline.copy(stage = LinkStage.APPROVAL, reason = "Approve pairing on the PC")
        hud.pairingRejected(100)
        assertEquals("Invalid pairing text · Try again", notice(now = 101)?.text)
        assertEquals(approval.reason, notice(approval, now = 102)?.text)
        assertNull(notice(now = 103))
        hud.pairingRejected(200)
        assertNull(notice(now = 3_200))
    }

    private fun notice(
        view: LinkView = offline, paused: Boolean = false, reason: String? = null,
        gyro: Boolean = false, sensor: Boolean = true, calibrated: Boolean = false,
        needsNeutral: Boolean = false, now: Long = 0, feedbackFresh: Boolean = true,
        visible: Boolean = true
    ) = hud.select(view, ConnectionPolicy.present(view, paused, feedbackFresh), paused,
        reason, gyro, sensor, calibrated, needsNeutral, now, visible)
}
