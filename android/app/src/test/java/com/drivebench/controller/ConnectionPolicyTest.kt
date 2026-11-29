package com.drivebench.controller

import com.drivebench.controller.ConnectionPolicy.Badge
import org.junit.Assert.*
import org.junit.Test

class ConnectionPolicyTest {
    @Test fun cellularDefaultDoesNotHideAvailableWifi() {
        val candidates=listOf(
            WifiCandidate("mobile",false,default=true),
            WifiCandidate("wifi",true,prefixes=listOf(Ipv4Prefix("192.168.222.56",24))))
        assertEquals("wifi",WifiSelection.choose(candidates,"192.168.222.201"))
    }
    @Test fun localSubnetWinsOverAnotherDefaultWifi() {
        val candidates=listOf(
            WifiCandidate("other",true,default=true,prefixes=listOf(Ipv4Prefix("192.168.10.5",24))),
            WifiCandidate("pc-lan",true,prefixes=listOf(Ipv4Prefix("192.168.222.56",24))))
        assertEquals("pc-lan",WifiSelection.choose(candidates,"192.168.222.201"))
    }
    @Test fun wifiSelectionDoesNotFallBackToMobileOrVpn() {
        assertNull(WifiSelection.choose(listOf(WifiCandidate("mobile",false,default=true)),"192.168.222.201"))
        assertNull(WifiSelection.choose(listOf(WifiCandidate("vpn",true,vpn=true)),"192.168.222.201"))
        assertEquals("wifi",WifiSelection.choose(listOf(WifiCandidate("wifi",true)),"192.168.222.201"))
    }
    @Test fun cidrMatchingHandlesBoundaryAndCanonicalAddresses() {
        assertTrue(Ipv4Prefix("192.168.222.10",24).matches("192.168.222.201"))
        assertFalse(Ipv4Prefix("192.168.222.10",24).matches("192.168.221.201"))
        assertFalse(Ipv4Prefix("192.168.222.10",32).matches("192.168.222.11"))
        assertTrue(Ipv4Prefix("10.0.0.1",8).matches("10.255.255.254"))
        assertNull(Ipv4.number("010.0.0.1"));assertNull(Ipv4.number("+10.0.0.1"));assertNull(Ipv4.number("192.168.1.999"))
    }
    @Test fun failedPairingReturnsToPracticeWithItsReasonAndNoResumeAction() {
        val error=LinkView(reason="Android could not expose Wi-Fi to the app",stage=LinkStage.FAILED)
        for(paused in listOf(false,true)) {
            val ui=ConnectionPolicy.present(error,paused,true)
            assertTrue(ui.message.contains(error.reason))
            assertTrue(ui.message.contains(ConnectionPolicy.PRACTICE_NOTICE))
            assertEquals(Badge.LINK_ISSUE, ui.badge)
            assertFalse(ui.enabled)
            assertEquals("LOCAL ONLY",ui.action)
        }
    }
    @Test fun setupShowsProgressUntilTheInputChannelIsReady() {
        val syncing = LinkView(connected = true, stage = LinkStage.SYNCHRONIZING)
        val ready = syncing.copy(ready = true, sync = true, real = true, stage = LinkStage.READY)
        assertEquals(Badge.SYNCING, ConnectionPolicy.present(syncing, true, false).badge)
        assertEquals(Badge.SYNCING, ConnectionPolicy.present(ready, true, false).badge)
        assertEquals(Badge.CONNECTED, ConnectionPolicy.present(ready, true, true).badge)
        assertEquals(Badge.DRY_RUN, ConnectionPolicy.present(ready.copy(real = false), true, true).badge)
    }
    @Test fun delayedFeedbackStillOffersStopAndHasADistinctStatus() {
        val driving = LinkView(connected = true, armed = true, ready = true, sync = true, real = true,
            stage = LinkStage.DRIVING, phase = DrivePhase.DRIVING)
        val delayed = ConnectionPolicy.present(driving.copy(feedbackDelayed = true), false, false)
        assertEquals(Badge.FEEDBACK_DELAYED, delayed.badge)
        assertEquals("STOP", delayed.action)
        assertTrue(delayed.enabled)
        assertFalse(driving.offlinePractice)
        assertEquals(Badge.CONNECTED, ConnectionPolicy.present(driving, false, true).badge)
    }
    @Test fun resumeRequiresBothAuthenticatedChannelsAndReadyOutput() {
        val ready=LinkView(connected=true,ready=true,sync=true,real=true,stage=LinkStage.READY,releaseConfirmed=true,neutralConfirmed=true)
        assertTrue(ConnectionPolicy.present(ready,true,true).enabled)
        assertFalse(ConnectionPolicy.present(ready.copy(armed=true),true,true).enabled)
        assertFalse(ConnectionPolicy.present(ready.copy(phase=DrivePhase.STOP_PENDING),true,true).enabled)
        assertFalse(ConnectionPolicy.present(ready,true,false).enabled)
        assertFalse(ConnectionPolicy.present(ready.copy(ready=false),true,true).enabled)
        assertFalse(ConnectionPolicy.present(ready.copy(sync=false),true,true).enabled)
        assertTrue(ConnectionPolicy.present(ready.copy(armed=true),false,false).enabled) // Stop stays available.
    }
    @Test fun pausedInstructionsDoNotAskToPressADisabledResumeOrDuplicateTheInstruction() {
        val waiting=ConnectionPolicy.Presentation(Badge.CONNECTED,"Waiting for acknowledged neutral controls…","WAITING…",false)
        val message=ConnectionPolicy.pauseMessage("Interruption lasted too long · tap Resume",waiting)
        assertFalse(message.contains("tap Resume",true));assertTrue(message.contains("Waiting for acknowledged neutral"))
        val ready=waiting.copy(action="RESUME",enabled=true)
        assertEquals(1,Regex("tap Resume",RegexOption.IGNORE_CASE).findAll(ConnectionPolicy.pauseMessage("PC: Connection remains unstable — tap Resume",ready)).count())
    }

}
