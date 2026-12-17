package com.drivebench.controller

import java.io.IOException
import javax.crypto.spec.SecretKeySpec
import org.junit.Assert.*
import org.junit.Test

class UsbTransportTest {
    private val tether = UsbInterface("rndis0", 6, Ipv4Prefix("192.168.40.1", 24))
    private val localPeer = "192.168.40.21"
    private val pin = "d".repeat(64)
    private val credential = "A".repeat(43)
    private val device = "B".repeat(43)
    private val nonce = "C".repeat(43)
    private val usb = ConnectionTransport.USB
    private val wifi = ConnectionTransport.WIFI
    private val wifiEndpoint = PcEndpoint("192.168.1.8", 49174)
    private val oldWifi = TrustedPc(pin, credential, device, wifiEndpoint)

    private fun qr(host: String, link: String = "", receiver: String = pin): PairInfo =
        PairInfo.parse("drivebench://pair?v=1&host=$host&port=49174&pin=$receiver&token=${"F".repeat(43)}$link")

    @Test fun tetherNamesStillRequireAnExactPrefixAndAsciiIndex() {
        for (name in listOf("rndis0", "usb12", "ncm01", "usb", "rndis", "ncm-1", "usb１", "wlan0", "usb1a"))
            assertEquals(name, Regex("(rndis|ncm|usb)[0-9]+").matches(name), UsbInterface.tetherName(name))
    }

    @Test fun usbRequiresExactlyOneOnLinkTetherInterface() {
        val wifiInterface = tether.copy(name = "wlan0", index = 4)
        val vpn = tether.copy(name = "tun0", index = 9)
        val otherTether = tether.copy(name = "ncm0", index = 7, prefix = Ipv4Prefix("192.168.41.1", 24))
        assertEquals(tether, UsbInterface.choose(listOf(wifiInterface, vpn, otherTether, tether), localPeer))
        assertNull(UsbInterface.choose(listOf(wifiInterface, vpn, otherTether), localPeer))
        assertNull(UsbInterface.choose(listOf(tether, tether.copy(name = "ncm0", index = 7)), localPeer))
        assertNull(UsbInterface.choose(listOf(tether), "192.168.40.1"))
        assertNull(UsbInterface.choose(listOf(tether.copy(prefix = Ipv4Prefix("192.168.40.1", 0))), localPeer))
    }

    @Test fun linkLocalUsesOnlyTheCurrentRecognizedTetherScope() {
        val local = UsbInterface("rndis0", 35, Ipv4Prefix("fe80::1234", 64))
        val replugged = local.copy(index = 25)
        val peer = PcEndpoint("fe80::cafe", 49174)
        assertEquals(local, UsbInterface.choose(listOf(tether, local.copy(name = "wlan0"), local), peer.host))
        assertNull(UsbInterface.choose(listOf(local, local.copy(name = "ncm0", index = 36)), peer.host))
        assertNull(UsbInterface.choose(listOf(local.copy(name = "wlan0"), local.copy(name = "tun0")), peer.host))
        val priorSocketAddress = local.endpoint(peer.host, peer.port)
        local.verifyScope(priorSocketAddress)
        replugged.verifyScope(replugged.endpoint(peer.host, peer.port))
        assertThrows(IOException::class.java) { replugged.verifyScope(priorSocketAddress) }
        assertThrows(IOException::class.java) { local.endpoint("2001:db8::1", 49174) }
        assertNull(usbLinkLocal("fe80::1%35"))
        assertNull(usbLinkLocal("::ffff:192.168.0.1"))
    }

    @Test fun wifiTrustAuthenticatesAFreshIpv6UsbInvitationAndCommitsOnlyItsEndpoint() {
        val invitation = qr("fe80::3ab2:726e:790d:6f23", "&link=usb")
        val request = PairingRequest.invitation(invitation, usb, oldWifi)
        assertTrue(request.resume)
        assertEquals(oldWifi, request.saved)
        assertEquals(usb, request.transport)
        assertEquals(invitation.endpoint, request.endpoint)
        assertEquals(pin, request.pin)
        assertEquals("", request.invitationToken)
        // Shared with the Windows persistent trust verifier.
        assertEquals("Xw8wXm9s3GyM73HU2kcuiS5Zf-IPJc_0blHgyW_qM3E",
            request.reconnectProof("challenge", 2, nonce))
        assertEquals(oldWifi.copy(usbEndpoint = invitation.endpoint), request.remember(device, ""))
        assertThrows(IllegalArgumentException::class.java) { request.reconnectProof("challenge", 1, nonce) }
        assertThrows(IllegalArgumentException::class.java) { request.reconnectProof("welcome", 2, nonce) }
        assertThrows(IllegalArgumentException::class.java) { request.reconnectProof("challenge", 2, "invalid") }
        assertThrows(IllegalArgumentException::class.java) { request.remember("D".repeat(43), "") }
    }

    @Test fun usbFirstPairingCanReconnectOverWifiAndRepeatedlySwitchAfterStorageReload() {
        val first = qr("fe80::abcd", "&link=usb")
        val firstRequest = PairingRequest.invitation(first, usb, null)
        assertFalse(firstRequest.resume)
        assertEquals(first.token, firstRequest.invitationToken)
        val usbOnly = firstRequest.remember(device, credential)
        assertEquals(first.endpoint, usbOnly.usbEndpoint)
        assertNull(usbOnly.wifiEndpoint)
        val wifiRequest = PairingRequest.invitation(qr(wifiEndpoint.host), wifi, usbOnly)
        assertTrue(wifiRequest.resume)
        assertEquals(SavedPairing.proof(oldWifi, nonce), wifiRequest.reconnectProof("challenge", 2, nonce))
        var record = wifiRequest.remember(device, "")
        val key = SecretKeySpec(ByteArray(32) { it.toByte() }, "AES")
        for (host in listOf("fe80::abcd", "fe80::dcba", "fe80::abcd")) {
            record = SavedPairing.openAll(SavedPairing.sealAll(listOf(record), key), key).single()
            val invitation = qr(host, "&link=usb")
            val usbRequest = PairingRequest.invitation(invitation, usb, record)
            assertEquals(SavedPairing.proof(oldWifi, nonce), usbRequest.reconnectProof("challenge", 2, nonce))
            record = usbRequest.remember(device, "")
            val cachedUsb = DiscoveredPc(pin, "Saved PC", host, invitation.endpoint.port, true)
            assertEquals(invitation.endpoint, SavedPairing.discovered(listOf(record), cachedUsb, usb).endpoint)
            val cachedWifi = DiscoveredPc(pin, "Saved PC", wifiEndpoint.host, wifiEndpoint.port, true)
            val wifiReconnect = SavedPairing.discovered(listOf(record), cachedWifi, wifi)
            assertEquals(wifiEndpoint, wifiReconnect.endpoint)
            assertEquals(SavedPairing.proof(oldWifi, nonce), wifiReconnect.reconnectProof("challenge", 2, nonce))
            record = wifiReconnect.remember(device, "")
            assertEquals(oldWifi.copy(usbEndpoint = invitation.endpoint), record)
        }
    }

    @Test fun rejectsWrongTransportScopeAddressesAndCredentialsWithoutFallingBack() {
        assertEquals(wifi, qr(localPeer).transport)
        assertEquals(usb, qr(localPeer, "&link=usb").transport)
        val usbQr = qr("fe80::abcd", "&link=usb")
        assertThrows(IllegalArgumentException::class.java) { qr(localPeer, "&link=unknown") }
        for (host in listOf("fe80::abcd%25rndis0", "2001:db8::1", "::ffff:192.168.0.1", "fe80::bad:::1")) {
            assertThrows(EndpointValidationException::class.java) { qr(host, "&link=usb") }
        }
        assertThrows(EndpointValidationException::class.java) { qr("fe80::abcd") }
        assertThrows(IllegalArgumentException::class.java) { PairingRequest.invitation(usbQr, wifi, oldWifi) }
        assertThrows(IllegalArgumentException::class.java) { PairingRequest.invitation(qr(localPeer), usb, oldWifi) }
        val untrusted = PairingRequest.invitation(qr("fe80::abcd", "&link=usb", "e".repeat(64)), usb, oldWifi)
        assertFalse(untrusted.resume)
        assertThrows(IllegalArgumentException::class.java) { untrusted.remember(device, "bad") }
        assertThrows(IllegalArgumentException::class.java) { oldWifi.copy(credential = "bad") }
        assertThrows(EndpointValidationException::class.java) { oldWifi.copy(usbEndpoint = PcEndpoint("fe80::1%25", 49174)) }
        val wifiPeer = DiscoveredPc(pin, "PC", localPeer, wifiEndpoint.port, true)
        assertThrows(EndpointValidationException::class.java) { SavedPairing.discovered(listOf(oldWifi), wifiPeer, usb) }
        assertFalse(usb.acceptsPeer(""))
        assertFalse(usb.acceptsPeer("wifi"))
        assertFalse(wifi.acceptsPeer("usb"))
        assertFalse(wifi.acceptsPeer("other"))
        assertTrue(wifi.acceptsPeer(""))
        assertTrue(wifi.acceptsPeer("wifi"))
        assertTrue(usb.acceptsPeer("usb"))
    }

    @Test fun unsupportedAndDeniedInterfaceOptionsAreDistinguished() {
        for (code in listOf("ENOPROTOOPT", "EPERM", "EACCES")) {
            val error = IOException("Socket could not bind", IOException("setsockopt: $code"))
            for (step in listOf(ConnectionStep.USB_TCP_BIND, ConnectionStep.USB_UDP_BIND)) {
                val failure = PairingFailure.capture(12, step, PairingOutcome.FAILED, error)
                assertEquals(code, failure.socketCode)
                assertEquals(step, failure.step)
            }
        }
    }
}
