package com.drivebench.controller

import org.junit.Assert.*
import org.junit.Test

class UsbTransportTest {
    private val tether = UsbInterface("rndis0", 6, Ipv4Prefix("192.168.40.1", 24))
    private val localPeer = "192.168.40.21"

    @Test fun usbRequiresExactlyOneOnLinkTetherInterface() {
        val wifi = tether.copy(name = "wlan0", index = 4)
        val vpn = tether.copy(name = "tun0", index = 9)
        val otherTether = tether.copy(name = "ncm0", index = 7, prefix = Ipv4Prefix("192.168.41.1", 24))
        assertEquals(tether, UsbInterface.choose(listOf(wifi, vpn, otherTether, tether), localPeer))
        assertNull(UsbInterface.choose(listOf(wifi, vpn, otherTether), localPeer))
        assertNull(UsbInterface.choose(listOf(tether, tether.copy(name = "ncm0", index = 7)), localPeer))
        assertNull(UsbInterface.choose(listOf(tether), "192.168.40.1"))
        assertNull(UsbInterface.choose(listOf(tether.copy(prefix = Ipv4Prefix("192.168.40.1", 0))), localPeer))
    }

    @Test fun usbInvitationAndBothAddressesRoundTripWithTheSameTrust() {
        val pin = "d".repeat(64)
        val token = "A".repeat(43)
        val uri = "drivebench://pair?v=1&host=$localPeer&port=49174&pin=$pin&token=$token"
        assertFalse(PairInfo.parse(uri).usbInvitation)
        val usb = PairInfo.parse("$uri&link=usb")
        assertTrue(usb.usbInvitation)
        assertThrows(IllegalArgumentException::class.java) { PairInfo.parse("$uri&link=unknown") }
        val wifi = PairInfo.parse(uri).copy(host = "192.168.1.8", device = "B".repeat(43), resume = true)
        val dual = wifi.copy(usbEndpoint = PcEndpoint(usb.host, usb.port))
        assertEquals(wifi, SavedPairing.decode(SavedPairing.encode(wifi)))
        assertEquals(dual, SavedPairing.decode(SavedPairing.encode(dual)))
        assertEquals(SavedPairing.proof(wifi, "C".repeat(43)), SavedPairing.proof(dual, "C".repeat(43)))
    }
    @Test fun linkLocalUsesOnlyTheRecognizedTetherScope() {
        val local = UsbInterface("rndis0", 35, Ipv4Prefix("fe80::1234", 64))
        val peer = "fe80::cafe"
        assertEquals(local, UsbInterface.choose(listOf(tether, local.copy(name = "wlan0"), local), peer))
        assertNull(UsbInterface.choose(listOf(local, local.copy(name = "ncm0", index = 36)), peer))
        assertNull(UsbInterface.choose(listOf(local.copy(name = "wlan0")), peer))
        local.verifyScope(local.endpoint(peer, 49174))
        assertThrows(java.io.IOException::class.java) { local.verifyScope(local.copy(index = 36).endpoint(peer, 49174)) }
        assertThrows(java.io.IOException::class.java) { local.endpoint("2001:db8::1", 49174) }
        assertNull(usbLinkLocal("fe80::1%35"))
        assertNull(usbLinkLocal("::ffff:192.168.0.1"))
    }

    @Test fun ipv6UsbQrAndReconnectPreserveScopeIndependentAddressAndIdentity() {
        val pin = "d".repeat(64)
        val token = "A".repeat(43)
        val uri = "drivebench://pair?v=1&host=fe80::abcd&port=49174&pin=$pin&token=$token"
        assertThrows(IllegalArgumentException::class.java) { PairInfo.parse(uri) }
        val usb = PairInfo.parse("$uri&link=usb")
        val trusted = usb.copy(resume = true, device = "B".repeat(43), usbInvitation = false,
            usbEndpoint = PcEndpoint(usb.host, usb.port), wifiKnown = false)
        val loaded = SavedPairing.decode(SavedPairing.encode(trusted))
        assertEquals(trusted, loaded)
        assertEquals(trusted, SavedPairing.discovered(listOf(loaded),
            DiscoveredPc(pin, "PC", loaded.host, loaded.port, true)))
    }

    @Test fun unsupportedAndDeniedInterfaceOptionsAreDistinguished() {
        for (code in listOf("ENOPROTOOPT", "EPERM", "EACCES")) {
            val error = java.io.IOException("Socket could not bind", java.io.IOException("setsockopt: $code"))
            for (step in listOf(ConnectionStep.USB_TCP_BIND, ConnectionStep.USB_UDP_BIND)) {
                val failure = PairingFailure.capture(12, step, PairingOutcome.FAILED, error)
                assertEquals(code, failure.socketCode)
                assertEquals(step, failure.step)
            }
        }
    }
}
