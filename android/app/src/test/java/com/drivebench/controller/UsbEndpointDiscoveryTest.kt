package com.drivebench.controller

import org.junit.Assert.*
import org.junit.Test
import java.net.InetAddress
import java.util.Base64
import javax.crypto.Mac
import javax.crypto.spec.SecretKeySpec

class UsbEndpointDiscoveryTest {
    @Test fun proofAuthorizesChangedEndpointWithoutUpdatingTrustBeforeTls() {
        val key = ByteArray(32) { it.toByte() }
        val encode = Base64.getUrlEncoder().withoutPadding()
        val saved = TrustedPc("a".repeat(64), encode.encodeToString(key), "b".repeat(43),
            usbEndpoint = PcEndpoint("fe80::2", 49174))
        val nonce = "c".repeat(43)
        val ip = "fe800000000000000000000000000003"
        val mac = Mac.getInstance("HmacSHA256").apply { init(SecretKeySpec(key, "HmacSHA256")) }
        val response = "DBUSB1 $nonce $ip 49174 " + encode.encodeToString(mac.doFinal(
            "DriveBench USB endpoint v1\n${saved.pin}\n${saved.device}\n$nonce\n$ip 49174".toByteArray()))
        val current = InetAddress.getByName("fe80::3")
        val verified = checkNotNull(UsbEndpointDiscovery.verify(saved, nonce, current, response))
        assertEquals(current, InetAddress.getByName(verified.host))
        assertEquals("fe80::2", saved.usbEndpoint?.host)
        val request = PairingRequest.reconnect(saved, verified, ConnectionTransport.USB)
        assertEquals(saved.device, request.remember(saved.device, "").device)
        assertEquals(verified, request.remember(saved.device, "").usbEndpoint)
        assertNull(UsbEndpointDiscovery.verify(saved, nonce, InetAddress.getByName("fe80::4"), response))
        assertNull(UsbEndpointDiscovery.verify(saved, "d".repeat(43), current, response))
        assertNull(UsbEndpointDiscovery.verify(saved, nonce, current, response.replace("49174", "49175")))
    }
}
