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
    @Test fun failureShowsTheReconnectReason() {
        val error = LinkView(reason = "Input recovery timed out · Reconnect", stage = LinkStage.FAILED)
        val ui = ConnectionPolicy.present(error, false)
        assertEquals(error.reason, ui.message)
        assertEquals(Badge.LINK_ISSUE, ui.badge)
    }
    @Test fun setupShowsProgressUntilControlsActivate() {
        val syncing = LinkView(connected = true, stage = LinkStage.SYNCHRONIZING)
        val ready = syncing.copy(ready = true, sync = true, real = true, stage = LinkStage.READY)
        val driving = ready.copy(armed = true, phase = DrivePhase.DRIVING)
        assertEquals(Badge.SYNCING, ConnectionPolicy.present(syncing, false).badge)
        assertEquals(Badge.SYNCING, ConnectionPolicy.present(ready, true).badge)
        assertEquals(Badge.CONNECTED, ConnectionPolicy.present(driving, true).badge)
        assertEquals(Badge.DRY_RUN, ConnectionPolicy.present(driving.copy(real = false), true).badge)
        assertEquals(Badge.FEEDBACK_DELAYED, ConnectionPolicy.present(driving, false).badge)
    }
    @Test fun activationRequiresBothAuthenticatedChannelsAndNeutralOutput() {
        val ready = LinkView(connected = true, ready = true, sync = true, releaseConfirmed = true, neutralConfirmed = true)
        assertTrue(ConnectionPolicy.canArm(ready, true))
        assertFalse(ConnectionPolicy.canArm(ready, false))
        for (v in listOf(ready.copy(armed = true), ready.copy(phase = DrivePhase.STOP_PENDING),
            ready.copy(ready = false), ready.copy(sync = false), ready.copy(neutralConfirmed = false))) {
            assertFalse(ConnectionPolicy.canArm(v, true))
        }
    }
}
