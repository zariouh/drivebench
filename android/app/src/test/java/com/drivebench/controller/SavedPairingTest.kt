package com.drivebench.controller

import org.junit.Assert.*
import org.junit.Test

class SavedPairingTest {
    private val info = PairInfo("192.168.1.8", 49174, "d".repeat(64), "A".repeat(43), true, "B".repeat(43))

    @Test fun encryptedRecordSurvivesRecreationAndRejectsTamperingOrAnotherKey() {
        val key = javax.crypto.spec.SecretKeySpec(ByteArray(32) { it.toByte() }, "AES")
        val encrypted = SavedPairing.seal(info, key)
        assertEquals(info, SavedPairing.open(encrypted, key))
        assertFalse(String(encrypted, Charsets.UTF_8).contains(info.token))
        assertFalse(encrypted.contentEquals(SavedPairing.seal(info, key)))
        val tampered = encrypted.copyOf().also { it[it.lastIndex] = (it.last().toInt() xor 1).toByte() }
        assertThrows(java.security.GeneralSecurityException::class.java) { SavedPairing.open(tampered, key) }
        assertThrows(java.security.GeneralSecurityException::class.java) {
            SavedPairing.open(encrypted, javax.crypto.spec.SecretKeySpec(ByteArray(32), "AES"))
        }
        assertThrows(IllegalArgumentException::class.java) { SavedPairing.open(ByteArray(4097), key) }
    }

    @Test fun savedRecordRoundTripsWithoutChangingReceiverIdentity() {
        val bytes = SavedPairing.encode(info)
        assertEquals(info, SavedPairing.decode(bytes))
        assertFalse(info.toString().contains(info.token))
        assertFalse(info.toString().contains(info.device))
        assertEquals("Xw8wXm9s3GyM73HU2kcuiS5Zf-IPJc_0blHgyW_qM3E", SavedPairing.proof(info, "C".repeat(43)))
    }

    @Test fun changedAddressKeepsPinDeviceAndCredential() {
        val moved = SavedPairing.address(info, " 10.0.0.23 ")
        assertEquals("10.0.0.23", moved.host)
        assertEquals(info.pin, moved.pin)
        assertEquals(info.token, moved.token)
        assertEquals(info.device, moved.device)
        assertTrue(moved.resume)
    }

    @Test fun proofIsBoundToTheNewChallengeReceiverAndDevice() {
        val proof = SavedPairing.proof(info, "C".repeat(43))
        assertNotEquals(proof, SavedPairing.proof(info, "D".repeat(43)))
        assertNotEquals(proof, SavedPairing.proof(info.copy(pin = "e".repeat(64)), "C".repeat(43)))
        assertNotEquals(proof, SavedPairing.proof(info.copy(device = "F".repeat(43)), "C".repeat(43)))
    }

    @Test fun malformedSavedOrAddressDataIsRejected() {
        for (bad in listOf("8.8.8.8", "example.com", "127.0.0.1", "192.168.1.999", "")) {
            assertThrows(IllegalArgumentException::class.java) { SavedPairing.address(info, bad) }
        }
        assertThrows(IllegalArgumentException::class.java) { SavedPairing.encode(info.copy(resume = false)) }
        assertThrows(IllegalArgumentException::class.java) { SavedPairing.encode(info.copy(device = "")) }
        assertThrows(IllegalArgumentException::class.java) { SavedPairing.decode(SavedPairing.encode(info) + byteArrayOf(1)) }
        assertThrows(IllegalArgumentException::class.java) { SavedPairing.proof(info, "bad") }
    }
}
