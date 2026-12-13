package com.drivebench.controller

import org.junit.Assert.*
import org.junit.Test

class HubDirectoryTest {
    private val a = DiscoveredPc("a".repeat(64), "Saved", "192.168.1.2", 49174, true)
    private val b = a.copy(identity = "b".repeat(64))
    @Test fun savedRowsAppearWithoutWaitingAndUnknownPcCannotBecomeTrusted() {
        assertEquals(listOf(a, b), HubDirectory.computers(listOf(a,b), emptyList()))
        assertEquals(listOf(a), HubDirectory.computers(listOf(a), listOf(b)))
    }
    @Test fun discoveryUpdatesPreserveSavedOrderAndIdentityWithDuplicateNames() {
        val moved = b.copy(host = "192.168.1.9", name = "Same")
        assertEquals(listOf(a.copy(name = "Same"), moved), HubDirectory.computers(listOf(a,b), listOf(moved,a.copy(name="Same"))))
        assertEquals(listOf(a,b), HubDirectory.computers(listOf(a,b), emptyList()))
    }
    @Test fun savedStatusRequiresEvidenceAndConnectionRequiresTheAuthenticatedIdentity() {
        val status = HubDirectory::status
        val offline = LinkView()
        val active = LinkView(connected = true)
        assertEquals(HubDirectory.Status.UNKNOWN, status(offline, false, false, false, false, true))
        assertEquals(HubDirectory.Status.CHECKING, status(offline, false, false, false, true, true))
        assertEquals(HubDirectory.Status.AVAILABLE, status(offline, false, false, true, false, true))
        assertEquals(HubDirectory.Status.CHECKING,
            status(LinkView(stage = LinkStage.CONNECTING), true, false, true, false, true))
        assertEquals(HubDirectory.Status.CONNECTED, status(active, false, true, false, false, true))
        assertEquals(HubDirectory.Status.UNKNOWN, status(active, true, false, true, false, true))
        assertEquals(HubDirectory.Status.FAILED,
            status(LinkView(stage = LinkStage.FAILED), true, false, true, false, true))
        assertEquals(HubDirectory.Status.INCOMPATIBLE, status(offline, false, false, false, false, false))
    }
    @Test fun largerFontAndNarrowLayoutsStackWithoutReducingTargets() {
        assertTrue(HubDirectory.wide(900,1f)); assertFalse(HubDirectory.wide(640,1f)); assertFalse(HubDirectory.wide(900,1.6f))
    }
    @Test fun repeatedDiscoveryCannotDuplicateOrReorderSavedComputers() {
        repeat(1000) { assertEquals(listOf(a,b), HubDirectory.computers(listOf(a,b),listOf(b,a,b))) }
    }
    @Test fun discoveredTransportsAreIndependentAndUnavailableEndpointsStayUnverified() {
        val usb = a.copy(transport = ConnectionTransport.USB, host = "fe80::2")
        val changed = usb.copy(host = "fe80::3")
        assertEquals(listOf(a), HubDirectory.computers(listOf(a, usb), listOf(a)))
        assertEquals(listOf(changed), HubDirectory.computers(listOf(a, usb), listOf(changed)))
        assertEquals(listOf(changed, a), HubDirectory.computers(listOf(a, usb), listOf(changed, a, changed)))
        assertEquals(listOf(usb, a), HubDirectory.computers(listOf(a, usb), emptyList()))
        assertEquals(listOf(changed, a, b), HubDirectory.computers(listOf(a, usb, b), listOf(b, a, changed)))
    }

    @Test fun duplicateRequestsAndActiveSessionSwitchesAreDisabled() {
        assertTrue(HubDirectory.canConnect(LinkView(), false, true))
        assertFalse(HubDirectory.canConnect(LinkView(), true, true))
        assertFalse(HubDirectory.canConnect(LinkView(), false, false))
        assertFalse(HubDirectory.canConnect(LinkView(stage=LinkStage.CONNECTING), false, true))
        assertFalse(HubDirectory.canConnect(LinkView(connected=true), false, true))
    }
}
