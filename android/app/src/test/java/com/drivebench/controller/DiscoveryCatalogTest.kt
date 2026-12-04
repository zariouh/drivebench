package com.drivebench.controller

import org.junit.Assert.*
import org.junit.Test
import javax.crypto.spec.SecretKeySpec

class DiscoveryCatalogTest {
    private val pin = "a".repeat(64)
    private fun attrs(id: String = pin, name: String = "Laptop", pv: String = "1", auth: String = "2") =
        mapOf("id" to id, "name" to name, "pv" to pv, "auth" to auth).mapValues { it.value.toByteArray() }
    private val wifi = ConnectionTransport.WIFI
    private val address = PcEndpoint("192.168.1.8", 49174)
    private val info = TrustedPc(pin, "A".repeat(43), "B".repeat(43), address)
    @Test fun duplicateNamesHaveIndependentStableIdentitiesAndTrustedOrdering() {
        val c = DiscoveryCatalog(); val g = c.reset()
        assertTrue(c.update(g, "one", "192.168.1.8", 49174, attrs(name = "Same name")))
        assertTrue(c.update(g, "two", "192.168.1.9", 49174, attrs("b".repeat(64), "Same name")))
        assertEquals(2, c.rows(setOf("b".repeat(64))).size)
        assertEquals("b".repeat(64), c.rows(setOf("b".repeat(64))).first().identity)
    }
    @Test fun renameAddressLossAndRediscoveryDoNotChangeTrust() {
        val c = DiscoveryCatalog(); val g = c.reset()
        c.update(g, "same", "192.168.1.8", 49174, attrs())
        c.update(g, "same", "10.0.0.9", 49175, attrs(name = "Renamed"))
        assertEquals("Renamed", c.rows(setOf(pin)).single().name)
        assertEquals("10.0.0.9", c.rows(setOf(pin)).single().host)
        c.lost(g, "same"); assertTrue(c.rows(setOf(pin)).isEmpty())
        assertTrue(c.update(g, "same", "10.0.0.9", 49174, attrs()))
    }
    @Test fun stoppedAndRetiredNetworkCallbacksCannotRepopulateTheList() {
        val c = DiscoveryCatalog(); val old = c.reset(); val current = c.reset()
        assertFalse(c.update(old, "late", "192.168.1.8", 49174, attrs()))
        c.update(current, "new", "192.168.1.8", 49174, attrs())
        c.lost(old, "new"); assertEquals(1, c.rows(setOf(pin)).size)
        c.reset(); assertTrue(c.rows(setOf(pin)).isEmpty())
    }
    @Test fun malformedIncompatibleAndPublicEndpointsNeverAuthorizeReconnect() {
        val c = DiscoveryCatalog(); val g = c.reset()
        for (host in listOf("8.8.8.8", "127.0.0.1", "example.com", "", "192.168.1.999", "fe80::1%wlan0", "%"))
            assertFalse(c.update(g, host.ifBlank { "empty" }, host, 49174, attrs()))
        assertFalse(c.update(g, "null", "192.168.1.8", 49174, attrs() + ("name" to null)))
        assertFalse(c.update(g, "bad-id", "192.168.1.8", 49174, attrs("bad")))
        assertFalse(c.update(g, "bad-port", "192.168.1.8", 1, attrs()))
        assertFalse(c.update(g, "secret", "192.168.1.8", 49174, attrs() + ("token" to "never-advertise".toByteArray())))
        assertTrue(c.update(g, "future", "192.168.1.8", 49174, attrs(pv = "9")))
        assertFalse(c.rows(setOf(pin)).single().compatible)
    }
    @Test fun spoofedIdentityStillUsesOriginalPinAndChallengeSecret() {
        val c = DiscoveryCatalog(); val g = c.reset()
        c.update(g, "spoof", "192.168.1.99", 49174, attrs())
        val advertised = c.rows(setOf(pin)).single()
        val endpoint = SavedPairing.discovered(listOf(info), advertised, wifi)
        assertEquals(info.pin, endpoint.pin); assertEquals(info, endpoint.saved)
        assertEquals(SavedPairing.proof(info, "C".repeat(43)), endpoint.reconnectProof("challenge", 2, "C".repeat(43)))
        assertFalse(LanWire.certificateMatches(byteArrayOf(1, 2, 3), endpoint.pin))
        assertThrows(IllegalArgumentException::class.java) { SavedPairing.discovered(listOf(info), advertised.copy(identity = "b".repeat(64)), wifi) }
        assertThrows(IllegalArgumentException::class.java) { SavedPairing.discovered(listOf(info), advertised.copy(compatible = false), wifi) }
    }
    @Test fun directoryStaysBoundedAndSanitizesNames() {
        val c = DiscoveryCatalog(); val g = c.reset()
        repeat(1000) { c.update(g, "service$it", "192.168.1.8", 49174,
            attrs(it.toString(16).padStart(64, '0'), "PC\n\u202e name")) }
        assertEquals(32, c.rows(emptySet()).size)
        assertFalse(c.rows(emptySet()).first().name.contains('\n'))
        assertFalse(c.rows(emptySet()).first().name.contains('\u202e'))
    }
    @Test fun multiplePcVaultMigratesPhase2AndKeepsIndependentCredentials() {
        val key = SecretKeySpec(ByteArray(32) { it.toByte() }, "AES")
        assertEquals(listOf(info), SavedPairing.openAll(SavedPairing.seal(info, key), key))
        val other = info.copy(pin = "b".repeat(64), credential = "D".repeat(43), device = "E".repeat(43))
        assertEquals(listOf(info, other), SavedPairing.openAll(SavedPairing.sealAll(listOf(info, other), key), key))
        assertThrows(IllegalArgumentException::class.java) { SavedPairing.sealAll(listOf(info, info), key) }
        assertThrows(IllegalArgumentException::class.java) { SavedPairing.sealAll(emptyList(), key) }
        assertThrows(IllegalArgumentException::class.java) { SavedPairing.sealAll(List(17) {
            info.copy(pin = it.toString(16).padStart(64, '0')) }, key) }
    }
    @Test fun manualEndpointSelectionUsesTheChosenPcCredentialWithoutDiscovery() {
        val savedAddress = PcEndpoint("10.0.0.8", 49174)
        val second = info.copy(pin = "b".repeat(64), wifiEndpoint = savedAddress, credential = "D".repeat(43), device = "E".repeat(43))
        val cached = DiscoveredPc(second.pin, "Saved PC", savedAddress.host, savedAddress.port, true)
        val request = SavedPairing.discovered(listOf(info, second), cached, wifi)
        assertEquals(second, request.saved)
        assertEquals(savedAddress, request.endpoint)
        val moved = SavedPairing.discovered(listOf(info, second), cached.copy(host = "10.0.0.9"), wifi)
        assertEquals(second, moved.saved)
        assertEquals(savedAddress.copy(host = "10.0.0.9"), moved.endpoint)
    }
    @Test fun repeatedDiscoverySessionsRejectRetiredResults() {
        val c = DiscoveryCatalog()
        repeat(1000) {
            val g = c.reset(); c.update(g, "one", "192.168.1.8", 49174, attrs())
            c.reset(); assertFalse(c.update(g, "late", "192.168.1.8", 49174, attrs()))
            assertTrue(c.rows(emptySet()).isEmpty())
        }
    }
    @Test fun forgetOnlySelectedPcCaseInsensitiveAndRetainOtherCredentials() {
        val second = info.copy(pin = "b".repeat(64), credential = "C".repeat(43))
        val rest = SavedPairing.without(listOf(info, second), pin.uppercase())
        assertEquals(listOf(second), rest)
        assertEquals(listOf(second), SavedPairing.without(rest, pin))
        assertTrue(SavedPairing.without(rest, second.pin).isEmpty())
        try { SavedPairing.discovered(rest, DiscoveredPc(pin, "Spoof", address.host, address.port, true), wifi); fail() }
        catch (_: IllegalArgumentException) { }
    }
    @Test fun forgetPersistsWithoutErasingOtherPcAndNeverReaddsRevokedIdentity() {
        val key = SecretKeySpec(ByteArray(32) { 8 }, "AES")
        val second = info.copy(pin = "b".repeat(64))
        val remaining = SavedPairing.without(SavedPairing.openAll(SavedPairing.sealAll(listOf(info, second), key), key), pin)
        assertEquals(listOf(second), SavedPairing.openAll(SavedPairing.sealAll(remaining, key), key))
        val c = DiscoveryCatalog(); val g = c.reset()
        c.update(g, "forgotten", address.host, address.port, attrs())
        assertFalse(c.rows(remaining.map { it.pin }.toSet()).single().identity in remaining.map { it.pin })
    }
    @Test fun connectionFailureGuidanceKeepsManualFallbackAndNeverSuggestsBypassingPin() {
        val trace = ConnectionTrace()
        assertTrue(trace.guidance(ConnectionStep.RECONNECT_AUTH).contains("revoked"))
        assertTrue(trace.guidance(ConnectionStep.TCP_CONNECT).contains("saved address"))
        assertTrue(trace.guidance(ConnectionStep.TLS_HANDSHAKE).contains("new QR"))
        trace.fail(ConnectionStep.TLS_HANDSHAKE, java.io.IOException("test failure"))
        assertTrue(trace.report("test").contains("test failure"))
    }
}
