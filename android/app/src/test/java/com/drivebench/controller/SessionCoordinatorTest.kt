package com.drivebench.controller

import org.junit.Assert.*
import org.junit.Test
import java.util.concurrent.CountDownLatch
import java.util.concurrent.Executors
import java.util.concurrent.TimeUnit

class SessionCoordinatorTest {
    private var inputSequence=0L
    private fun ready(): Pair<SessionCoordinator,PauseHistory> {
        val history=PauseHistory();val state=SessionCoordinator(history)
        state.connected();state.ack(ControlAck(false,true,true,1,0,"Connected",true),1_000_000)
        neutral(state,1_000_000)
        return state to history
    }
    private fun neutral(state: SessionCoordinator, now: Long) {
        val sequence=++inputSequence
        state.sending(sequence,SendPlan(state.view.epoch,false,false),now)
        state.feedback(sequence,0,now)
    }
    private fun snapshot(state: SessionCoordinator, now: Long=1_010_000, enabled: Boolean=true)=
        PhoneSnapshot(Controls(throttle=1f),now,now,now,false,enabled,state.view.armGeneration,true,
            if(enabled) DisabledReason.NONE else DisabledReason.ENGINE_PAUSED,state.view.epoch)
    private fun drive(state: SessionCoordinator) {
        assertTrue(state.activateAt(1_001_000))
        state.ack(ControlAck(true,true,true,2,1,"Driving",true),1_002_000)
    }
    @Test fun backgroundReleaseDuringLostGrantStillWaitsForItsOwnStop() {
        val (s, _) = ready()
        assertTrue(s.activateAt(1_001_000))
        s.release(PauseCause.FOCUS_LOST,1_002_000)
        s.ack(ControlAck(false,false,true,3,1,"Controller unavailable",true),1_003_000)
        assertEquals(DrivePhase.STOP_PENDING,s.view.phase)
        assertFalse(s.view.releaseConfirmed)
        s.ack(ControlAck(false,false,true,4,2,"Stopped",true),1_004_000)
        assertNull(s.terminalFailure())
        assertTrue(s.view.releaseConfirmed)
        assertFalse(s.activateAt(1_005_000))
    }

    @Test fun controllerLossBetweenGrantAndAckNeverPublishesDriving() {
        val (s, _) = ready()
        assertTrue(s.activateAt(1_001_000))
        s.ack(ControlAck(false,false,true,3,1,"Controller unavailable",true),1_002_000)
        assertNull(s.terminalFailure())
        assertEquals(DrivePhase.PAUSED,s.view.phase)
        assertEquals(0L,s.view.armGeneration)
        assertFalse(s.activateAt(1_003_000))
    }

    @Test fun unavailableControllerRequiresNewNeutralAndGrantEvenDuringRecovery() {
        for (recovering in listOf(false, true)) {
            val (s, _) = ready()
            drive(s)
            val old = s.plan(snapshot(s),1_010_000,1_010_000)!!
            assertTrue(old.armed)
            if (recovering)
                s.ack(ControlAck(false,false,true,3,1,"Recovering",true,recovering=true),1_011_000)
            val epoch = s.view.epoch + 1
            s.ack(ControlAck(false,false,true,epoch,1,"Controller unavailable",true),1_012_000)
            assertNull(s.terminalFailure())
            assertEquals(DrivePhase.PAUSED,s.view.phase)
            assertFalse(s.sending(20,old,1_012_001))
            s.ack(ControlAck(false,true,true,epoch,1,"Ready",true),1_013_000)
            assertFalse(s.activateAt(1_014_000))
            neutral(s,1_015_000)
            assertTrue(s.activateAt(1_016_000))
            s.ack(ControlAck(true,true,true,epoch+1,2,"Driving",true),1_017_000)
            assertEquals(2L,s.view.armGeneration)
            assertEquals(DrivePhase.DRIVING,s.view.phase)
        }
    }

    @Test fun pausedResumeCanWaitForANewNeutralProofWithoutChangingSessionIntent() {
        val (state, history) = ready()
        assertTrue(state.canArm(true, 1_050_000))
        val epoch = state.view.epoch
        assertFalse(state.canArm(true, 1_150_001))
        assertFalse(state.activateAt(1_150_001))
        assertEquals(LinkCommand(), state.command())
        assertEquals(DrivePhase.PAUSED, state.view.phase)
        neutral(state, 1_160_000)
        assertTrue(state.canArm(true, 1_160_001))
        assertEquals(epoch, state.view.epoch)
        assertEquals(DrivePhase.PAUSED, state.view.phase)
        assertEquals(LinkCommand(), state.command())
        assertNull(history.reason)
    }
    @Test fun resumeRequiresAcknowledgedUnarmedStateAndDoesNotRepeatPendingRequest() {
        val s=SessionCoordinator(PauseHistory());s.connected()
        assertFalse(s.activateAt(1_000_000))
        s.ack(ControlAck(false,true,true,1,0,"Ready",true),1_000_000)
        assertFalse(s.activateAt(1_000_001));neutral(s,1_000_001)
        assertFalse(s.canArm(false, 1_001_000));assertTrue(s.activateAt(1_001_000))
        assertFalse(s.activateAt(1_001_001));assertEquals(1L,s.command().id)
        assertEquals(DrivePhase.ARM_PENDING,s.view.phase)
        assertFalse(s.plan(snapshot(s),1_010_000,1_010_000)!!.armed)
    }
    @Test fun quickResumeAgainstOldArmedViewIsRejectedWithoutFalseInactivePause() {
        val (s,h)=ready();drive(s)
        s.release(PauseCause.DISCONNECT_REQUESTED,1_003_000)
        assertTrue(s.view.armed);assertFalse(s.canArm(true,1_004_000));assertFalse(s.activateAt(1_004_000))
        val plan=s.plan(snapshot(s,1_004_000,false),1_004_000,1_004_000)!!
        assertTrue(plan.withoutInput);assertFalse(plan.armed)
        assertTrue(h.report().contains(PauseCause.DISCONNECT_REQUESTED.message))
        s.ack(ControlAck(false,true,true,3,2,"Stopped",true),1_005_000)
        neutral(s,1_005_001);assertTrue(s.canArm(true,1_006_000))
    }
    @Test fun olderDisarmAckCannotEraseNewerResumeIntent() {
        val (s,_)=ready();drive(s);s.release(PauseCause.DISCONNECT_REQUESTED,1_003_000)
        val stopped=ControlAck(false,true,true,3,2,"Stopped",true)
        s.ack(stopped,1_004_000);neutral(s,1_004_001);assertTrue(s.activateAt(1_005_000))
        s.ack(stopped,1_006_000)
        assertEquals(DrivePhase.ARM_PENDING,s.view.phase);assertEquals(3L,s.command().id)
        s.ack(ControlAck(true,true,true,4,3,"Driving",true),1_007_000)
        assertEquals(DrivePhase.DRIVING,s.view.phase);assertEquals(2L,s.view.armGeneration)
    }
    @Test fun ackAndResumePublicationRemainCoherentWhenThreadsCompete() {
        val pool=Executors.newFixedThreadPool(2)
        try { repeat(150) {
            val (s,_)=ready();val start=CountDownLatch(1)
            val a=pool.submit { start.await();s.ack(ControlAck(false,true,true,1,0,"Ready",true),1_001_000) }
            val b=pool.submit<Boolean> { start.await();s.activateAt(1_001_000) }
            start.countDown();a.get(2,TimeUnit.SECONDS);assertTrue(b.get(2,TimeUnit.SECONDS))
            assertEquals(DrivePhase.ARM_PENDING,s.view.phase);assertEquals("arm",s.command().name)
        } } finally { pool.shutdownNow() }
    }
    @Test fun cancellationDuringArmCannotBeRevivedByLateGrant() {
        val (s,h)=ready();assertTrue(s.activateAt(1_001_000))
        s.release(PauseCause.FOCUS_LOST,1_002_000)
        s.ack(ControlAck(true,true,true,2,1,"Driving",true),1_003_000)
        assertEquals(DrivePhase.STOP_PENDING,s.view.phase);assertEquals(0L,s.view.armGeneration)
        assertTrue(s.plan(snapshot(s),1_010_000,1_010_000)!!.withoutInput)
        assertTrue(h.report().contains(PauseCause.FOCUS_LOST.message))
        s.ack(ControlAck(false,true,true,3,2,"Stopped",true),1_011_000)
        assertEquals(DrivePhase.PAUSED,s.view.phase)
    }
    @Test fun permissionWaitNeverReusesOldGenerationAndCannotSkipForever() {
        val (s,h)=ready();val old=snapshot(s,1_001_000)
        drive(s)
        assertNull(s.plan(old,1_010_000,1_010_000))
        assertNull(s.plan(old,1_052_000,1_052_000))
        val release=s.plan(old,1_052_001,1_052_001)!!
        assertTrue(release.suspend);assertFalse(release.armed);assertFalse(release.stop)
        assertNull(h.reason);assertTrue(h.report().contains("fresh control generation"))
    }
    @Test fun terminalFaultCannotRetryEvenWithFreshInput() {
        val (s,h)=ready();drive(s)
        assertTrue(s.plan(snapshot(s),1_010_000,1_010_000)!!.armed)
        s.ack(ControlAck(false,true,true,3,1,"Input source deadline expired",true,terminal=true),1_011_000)
        assertNotNull(s.plan(snapshot(s,1_012_000),1_012_000,1_012_000)!!.disconnect)
        assertTrue(h.reason!!.contains("Input source deadline expired"))
        neutral(s,1_012_001);assertFalse(s.activateAt(1_013_000))
    }
    @Test fun rejectedArmRequiresNewNeutralBeforeRetrying() {
        val (s,_)=ready();assertTrue(s.activateAt(1_001_000))
        s.ack(ControlAck(false,true,true,1,1,"Waiting for neutral",true),1_002_000)
        assertEquals(DrivePhase.PAUSED,s.view.phase)
        assertFalse(s.activateAt(1_003_000))
        neutral(s,1_004_000)
        assertTrue(s.activateAt(1_005_000))
    }
    @Test fun returnFeedbackIsDiagnosticWhileRealUiStallAndStopStillNeutralize() {
        val (s,h)=ready();drive(s)
        assertTrue(s.plan(snapshot(s,1_151_000),1_151_000,1_001_000)!!.armed)
        assertTrue(s.plan(snapshot(s,1_151_001),1_151_001,1_001_000)!!.armed)
        assertTrue(s.view.feedbackDelayed);assertEquals(DrivePhase.DRIVING,s.view.phase)
        assertNull(h.reason);assertEquals("arm",s.command().name)
        s.release(PauseCause.CONNECTION_MENU,1_152_000)
        assertTrue(h.report().contains(PauseCause.CONNECTION_MENU.message))
        val (u,uh)=ready();drive(u)
        assertTrue(u.plan(snapshot(u,1_002_000),1_052_001,1_052_001)!!.suspend)
        assertNull(uh.reason);assertTrue(uh.report().contains(PauseCause.UI_DELAY.message))
    }
    @Test fun disabledFocusAndBackgroundGetSpecificReasons() {
        for((disabled,cause) in listOf(DisabledReason.WINDOW_FOCUS to PauseCause.FOCUS_LOST,
            DisabledReason.BACKGROUND to PauseCause.APP_BACKGROUND,DisabledReason.ENGINE_PAUSED to PauseCause.INPUT_DISABLED)) {
            val (s,h)=ready();drive(s)
            assertNotNull(s.plan(snapshot(s).copy(enabled=false,disabledReason=disabled),1_010_000,1_010_000)!!.disconnect)
            assertTrue(h.reason!!.startsWith(cause.message))
        }
    }
    @Test fun pendingAcknowledgementsAreBoundedAndClosedSessionsCannotReturn() {
        val (s,_)=ready();assertTrue(s.activateAt(1_001_000))
        val plan=s.plan(snapshot(s,3_001_001),3_001_001,3_001_001)!!
        assertNotNull(plan.disconnect);assertFalse(plan.armed)
        s.close();s.ack(ControlAck(true,true,true,2,1,"Driving",true),3_002_000)
        assertFalse(s.view.connected);assertFalse(s.activateAt(3_003_000))
        assertNull(s.plan(snapshot(s),3_004_000,3_004_000))
    }
    @Test fun neutralProofMustMatchCurrentEpochAndRemainFresh() {
        val (s,_)=ready();assertTrue(s.canArm(true,1_149_999));assertFalse(s.canArm(true,1_150_001))
        neutral(s,1_151_000);assertTrue(s.canArm(true,1_151_001))
        assertTrue(s.activateAt(1_151_002));s.ack(ControlAck(true,true,true,2,1,"Driving",true),1_151_003)
        s.release(PauseCause.DISCONNECT_REQUESTED,1_152_000);s.ack(ControlAck(false,true,true,3,2,"Stopped",true),1_153_000)
        s.feedback(2,0,1_153_001);assertFalse(s.canArm(true,1_153_001))
        neutral(s,1_153_002);assertTrue(s.canArm(true,1_153_002))
    }
    @Test fun newerRejectedStatusCannotConsumeTheOlderEligibleProofAndEchoTimeMustMatch() {
        val s = SessionCoordinator(PauseHistory())
        s.connected()
        val at = 1_000_000L
        s.ack(ControlAck(false, true, true, 1, 0, "Ready", true), at)
        s.sending(1, SendPlan(1, false, false), at)
        s.sending(2, SendPlan(1, false, false), at + 1_000)
        s.feedback(2, 32, at + 2_000, inputSentUs = at + 1_000)
        s.feedback(1, 0, at + 3_000, inputSentUs = at + 1)
        assertFalse(s.canArm(true, at + 3_000))
        s.feedback(1, 0, at + 4_000, inputSentUs = at)
        assertTrue(s.canArm(true, at + 4_000))
    }

    @Test fun delayedOrRepeatedNeutralFeedbackCannotRenewProof() {
        val (s,_)=ready()
        s.sending(2,SendPlan(1,false,false),1_000_000)
        s.feedback(2,0,1_150_001);assertFalse(s.canArm(true,1_150_001))
        s.sending(3,SendPlan(1,false,false),1_151_000)
        s.feedback(3,0,1_152_000);assertTrue(s.canArm(true,1_152_000))
        s.feedback(3,0,1_301_001);assertFalse(s.canArm(true,1_301_001))
    }
    @Test fun staleEpochAndUnissuedCommandAreRejected() {
        val (s,_)=ready();drive(s)
        for(ack in listOf(ControlAck(false,true,true,1,1,"old",true),ControlAck(false,true,true,3,100,"future",true))) {
            try { s.ack(ack,1_010_000);fail("invalid acknowledgement accepted") } catch(_: IllegalArgumentException) {}
        }
    }
    @Test fun pcRecoveryKeepsGenerationAndRequiresNewProducerPublication() {
        val (s,h)=ready();drive(s)
        val cached=snapshot(s,1_010_000)
        s.ack(ControlAck(false,true,true,3,1,"Recovering",true,true),1_011_000)
        assertEquals(DrivePhase.RECOVERING,s.view.phase);assertEquals(1L,s.view.armGeneration)
        assertFalse(s.plan(cached,1_012_000,1_012_000)!!.armed)
        assertFalse(s.plan(cached.copy(recoveryEpoch=3),1_012_000,1_012_000)!!.armed)
        assertTrue(s.plan(snapshot(s,1_013_000),1_014_000,1_014_000)!!.armed)
        s.ack(ControlAck(true,true,true,3,1,"Driving",true,recoveries=1),1_015_000)
        assertEquals(DrivePhase.DRIVING,s.view.phase);assertEquals(1L,s.view.armGeneration)
        assertNull(h.reason);assertTrue(h.report().contains("Automatic recoveries: 1"))
    }
    @Test fun localUiGapCannotSendCachedActiveUntilPcChallengeAndRealInputProgress() {
        val (s,_)=ready();drive(s)
        val p=snapshot(s,1_140_000)
        assertTrue(s.plan(p,1_200_000,1_002_000)!!.suspend)
        assertEquals("suspend",s.command().name)
        // Old armed ACK predates our request. It must not cancel suspension.
        s.ack(ControlAck(true,true,true,2,1,"Driving",true),1_201_000)
        assertEquals(DrivePhase.RECOVERING,s.view.phase)
        assertFalse(s.plan(p,1_202_000,1_202_000)!!.armed)
        s.ack(ControlAck(false,true,true,3,2,"Recovering",true,true),1_203_000)
        assertFalse(s.plan(p,1_204_000,1_204_000)!!.armed)
        assertTrue(s.plan(snapshot(s,1_205_000),1_205_000,1_205_000)!!.armed)
    }
    @Test fun recoveryTimeoutAndAllExplicitCancellationsBeatLateGrants() {
        for(cause in listOf(PauseCause.DISCONNECT_REQUESTED,PauseCause.FOCUS_LOST,PauseCause.APP_BACKGROUND,
            PauseCause.TOUCH_CANCELLED,PauseCause.MODE_CHANGED,PauseCause.CENTER_CHANGED)) {
            val (s,h)=ready();drive(s)
            s.ack(ControlAck(false,true,true,3,1,"Recovering",true,true),1_011_000)
            s.release(cause,1_012_000)
            s.ack(ControlAck(true,true,true,3,1,"Driving",true),1_013_000)
            val plan=s.plan(snapshot(s,1_014_000),1_014_000,1_014_000)!!
            assertTrue(plan.withoutInput);assertFalse(plan.armed);assertEquals(DrivePhase.STOP_PENDING,s.view.phase)
            assertTrue(h.report().contains(cause.message))
        }
        val (s,h)=ready();drive(s)
        s.ack(ControlAck(false,true,true,3,1,"Recovering",true,true),1_011_000)
        assertNotNull(s.plan(snapshot(s,2_011_000),2_011_000,2_011_000)!!.disconnect)
        assertTrue(h.reason!!.startsWith("Input recovery timed out"))
    }
    @Test fun touchUpDuringInterruptionPublishesNeutralInsteadOfResurrectingThrottle() {
        val (s,_)=ready();drive(s)
        val engine=ControlEngine();engine.down(9,Role.PEDALS,100f,100f);engine.move(9,100f,0f)
        assertTrue(engine.output().throttle>0)
        s.ack(ControlAck(false,true,true,3,1,"Recovering",true,true),1_011_000)
        engine.up(9)
        val current=snapshot(s,1_012_000).copy(controls=engine.output())
        assertTrue(s.plan(current,1_013_000,1_013_000)!!.armed)
        assertEquals(0f,current.controls.throttle,0f)
    }
    @Test fun recoveryBeforeInitialArmAckCannotActivateAnUnconfirmedGeneration() {
        val (s,_)=ready();assertTrue(s.activateAt(1_001_000))
        s.ack(ControlAck(false,true,true,3,1,"Recovering",true,true),1_011_000)
        val plan = checkNotNull(s.plan(snapshot(s,1_012_000),1_013_000,1_013_000))
        assertFalse(plan.armed)
        assertNotNull(plan.disconnect)
    }

    @Test fun stopOrNewChallengeInvalidatesAnAlreadyPreparedActiveSend() {
        repeat(200) { index ->
            val (s,_)=ready();drive(s)
            val before=s.plan(snapshot(s),1_010_000,1_010_000)!!
            s.release(if(index%2==0) PauseCause.DISCONNECT_REQUESTED else PauseCause.FOCUS_LOST,1_010_001)
            assertFalse(s.sending(12,before,1_010_002))
            assertTrue(s.sending(13,s.plan(snapshot(s),1_010_003,1_010_003)!!,1_010_004))
        }
    }

    @Test fun feedbackForRejectedNeutralDataCannotConfirmFreshNeutralProof() {
        val s=SessionCoordinator(PauseHistory());s.connected()
        s.ack(ControlAck(false,true,true,1,0,"Ready",true),1_000_000)
        s.sending(1,SendPlan(1,false,false),1_000_000)
        s.feedback(1,32,1_001_000)
        assertFalse(s.canArm(true,1_001_000))
    }

    @Test fun recorded394msFeedbackGapDoesNotConsumeRecoveryBeforeFreshChallengeInputCanReturn() {
        val (s,h)=ready();drive(s)
        s.plan(snapshot(s,1_090_000),1_151_000,1_000_000)
        assertEquals(DrivePhase.RECOVERING,s.view.phase)
        // Frozen log:308ms after suspension, fresh feedback is65ms old and UI input is6ms old.
        val waiting=s.plan(snapshot(s,1_453_000),1_459_000,1_394_000)!!
        assertFalse(waiting.stop);assertFalse(waiting.armed);assertTrue(waiting.suspend)
        assertEquals(DrivePhase.RECOVERING,s.view.phase);assertNull(h.reason)
        s.ack(ControlAck(false,true,true,3,2,"Recovering",true,true),1_470_000)
        assertFalse(s.plan(snapshot(s,1_469_000),1_471_000,1_470_000)!!.armed)
        assertTrue(s.plan(snapshot(s,1_486_000),1_486_000,1_480_000)!!.armed)
        s.ack(ControlAck(true,true,true,3,2,"Driving",true,recoveries=1),1_500_000)
        assertEquals(DrivePhase.DRIVING,s.view.phase);assertNull(h.reason)
    }
    @Test fun returningFeedbackAndRepeatedRecoveryAcksNeverExtendTheFixedWindow() {
        val (s,h)=ready();drive(s)
        s.plan(snapshot(s,1_090_000),1_151_000,1_000_000)
        repeat(8) { i ->
            val at=1_200_000+i*100_000L
            s.ack(ControlAck(false,true,true,3,2,"Recovering",true,true),at)
            val p=s.plan(snapshot(s,at),at,at)!!
            assertFalse(p.stop)
        }
        val expired=s.plan(snapshot(s,2_151_000),2_151_000,2_151_000)!!
        assertNotNull(expired.disconnect);assertFalse(expired.armed)
        assertTrue(h.reason!!.contains("Input recovery timed out"))
    }

    @Test fun halfSecondReturnOnlyBlackoutDoesNotSuspendFreshForwardInput() {
        val (s,h)=ready();drive(s)
        for(at in 1_010_000L..1_510_000L step 16_667) {
            val p=s.plan(snapshot(s,at),at,1_001_000)!!
            assertTrue(p.armed);assertFalse(p.stop);assertFalse(p.suspend)
        }
        assertTrue(s.view.feedbackDelayed);assertNull(h.reason);assertEquals("arm",s.command().name)
        assertTrue(s.plan(snapshot(s,1_520_000),1_520_000,1_519_000)!!.armed);assertFalse(s.view.feedbackDelayed)
        s.release(PauseCause.DISCONNECT_REQUESTED,1_521_000);assertFalse(s.canArm(false,1_522_000))
    }
    @Test fun missedGrantRenewsEpisodeOnlyWithAuthenticatedCompletedProgress() {
        val (s,h)=ready();drive(s)
        s.ack(ControlAck(false,true,true,3,1,"Recovering",true,true,0),1_011_000)
        s.ack(ControlAck(false,true,true,4,1,"Recovering",true,true,1),1_900_000)
        assertTrue(s.plan(snapshot(s,2_050_000),2_050_000,1_002_000)!!.armed)
        s.ack(ControlAck(true,true,true,4,1,"Driving",true,false,2),2_051_000)
        assertEquals(DrivePhase.DRIVING,s.view.phase);assertNull(h.reason)
    }
    @Test fun newEpochAloneDoesNotRenewAndOldProgressIsRejected() {
        val (s,h)=ready();drive(s)
        s.ack(ControlAck(false,true,true,3,1,"Recovering",true,true,0),1_011_000)
        s.ack(ControlAck(false,true,true,4,1,"Recovering",true,true,0),1_900_000)
        assertNotNull(s.plan(snapshot(s,2_011_000),2_011_000,2_011_000)!!.disconnect);assertNotNull(h.reason)
        val (u,_)=ready();drive(u);u.ack(ControlAck(true,true,true,4,1,"Driving",true,false,1),1_012_000)
        assertEquals(DrivePhase.DRIVING,u.view.phase)
        try {u.ack(ControlAck(true,true,true,4,1,"old",true,false,0),1_013_000);fail("counter regressed")}
        catch(_: IllegalArgumentException) {}
    }
}
