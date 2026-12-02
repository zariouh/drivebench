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
}
