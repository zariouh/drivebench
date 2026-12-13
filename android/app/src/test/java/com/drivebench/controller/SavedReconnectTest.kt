package com.drivebench.controller

import org.junit.Assert.*
import org.junit.Test

class SavedReconnectTest {
    private val pin = "a".repeat(64)
    private val other = "b".repeat(64)
    private val wifi = PcEndpoint("192.168.2.2", 5000)
    private val usb4 = UsbInterface("rndis0", 7, Ipv4Prefix("192.168.42.1", 24))
    private val usb6 = UsbInterface("rndis0", 7, Ipv4Prefix("fe80::1", 64))
    private val moved = PcEndpoint("192.168.42.22", 6000)
    private val proof = ReconnectRoute(pin, moved, ReconnectBinding.Usb(usb4))

    @Test fun savedAddressAndUnscopedAnnouncementAreNotAvailableRoutes() {
        val unscoped = DiscoveredPc(pin, "My PC", wifi.host, wifi.port, true)
        assertNull(HubDirectory.preferredRoute(pin, null, emptyList()))
        assertNull(HubDirectory.preferredRoute(pin, null, listOf(unscoped)))
        assertNull(HubDirectory.preferredRoute(other, proof, listOf(unscoped)))
    }

    @Test fun usbProofSelectsTheActualEndpointOnlyForItsSavedPin() {
        assertEquals(proof, HubDirectory.preferredRoute(pin, proof, emptyList()))
        assertEquals(ConnectionTransport.USB, proof.transport)
        val saved = TrustedPc(pin, "c".repeat(43), "d".repeat(43), wifi)
        val remembered = PairingRequest.reconnect(saved, proof.endpoint, proof.transport)
            .remember(saved.device, saved.credential)
        assertEquals(wifi, remembered.wifiEndpoint)
        assertEquals(moved, remembered.usbEndpoint)
        assertEquals(saved.credential, remembered.credential)
    }

    @Test fun usbDiscoverySupportsWifiOnlyTrustAndUsesOneUnambiguousTether() {
        assertEquals(listOf(usb4, usb6), usbDiscoveryScopes(listOf(usb6, usb4), null))
        assertEquals(listOf(usb6, usb4), usbDiscoveryScopes(listOf(usb6, usb4), PcEndpoint("fe80::2", 6000)))
        val secondTether = usb4.copy(name = "ncm0", index = 11, prefix = Ipv4Prefix("192.168.43.1", 24))
        val bindings = listOf(secondTether, usb4, usb6)
        assertTrue(usbDiscoveryScopes(bindings, null).isEmpty())
        assertEquals(listOf(usb4, usb6), usbDiscoveryScopes(bindings, moved))
        assertEquals(listOf(usb6), usbDiscoveryScopes(listOf(usb6), moved))
    }
}
