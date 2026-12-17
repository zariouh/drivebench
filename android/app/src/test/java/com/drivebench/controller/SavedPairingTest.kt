package com.drivebench.controller

import java.io.ByteArrayOutputStream
import java.io.DataOutputStream
import javax.crypto.Cipher
import javax.crypto.spec.GCMParameterSpec
import javax.crypto.spec.SecretKeySpec
import org.junit.Assert.*
import org.junit.Test

class SavedPairingTest {
    private val info = TrustedPc("d".repeat(64), "A".repeat(43), "B".repeat(43), PcEndpoint("192.168.1.8", 49174))

    @Test fun unchangedReconnectMatchesOnlyTheSameCompleteRecord() {
        fun reconnect(pc: TrustedPc, endpoint: PcEndpoint, transport: ConnectionTransport) =
            PairingRequest.reconnect(pc, endpoint, transport).remember(pc.device, "")
        val usb = PcEndpoint("fe80::1234", 49174)
        val both = reconnect(info, usb, ConnectionTransport.USB)
        assertNotEquals(info, both)
        assertEquals(both, reconnect(both, usb, ConnectionTransport.USB))
        assertEquals(both, reconnect(both, info.wifiEndpoint!!, ConnectionTransport.WIFI))
        assertNotEquals(both, reconnect(both, usb.copy(port = 49175), ConnectionTransport.USB))
        assertNotEquals(both, both.copy(credential = "Z".repeat(43)))
    }

    @Test fun encryptedRecordSurvivesRecreationAndRejectsTamperingOrAnotherKey() {
        val key = SecretKeySpec(ByteArray(32) { it.toByte() }, "AES")
        val encrypted = SavedPairing.seal(info, key)
        assertEquals(info, SavedPairing.open(encrypted, key))
        assertFalse(String(encrypted, Charsets.UTF_8).contains(info.credential))
        assertFalse(encrypted.contentEquals(SavedPairing.seal(info, key)))
        val tampered = encrypted.copyOf().also { it[it.lastIndex] = (it.last().toInt() xor 1).toByte() }
        assertThrows(java.security.GeneralSecurityException::class.java) { SavedPairing.open(tampered, key) }
        assertThrows(java.security.GeneralSecurityException::class.java) {
            SavedPairing.open(encrypted, SecretKeySpec(ByteArray(32), "AES"))
        }
        assertThrows(IllegalArgumentException::class.java) { SavedPairing.open(ByteArray(4097), key) }
    }

    @Test fun savedRecordRoundTripsWithoutChangingReceiverIdentity() {
        val bytes = SavedPairing.encode(info)
        assertEquals(info, SavedPairing.decode(bytes))
        assertFalse(info.toString().contains(info.credential))
        assertFalse(info.toString().contains(info.device))
        assertEquals("Xw8wXm9s3GyM73HU2kcuiS5Zf-IPJc_0blHgyW_qM3E", SavedPairing.proof(info, "C".repeat(43)))
    }

    @Test fun changedAddressKeepsPinDeviceAndCredential() {
        val moved = SavedPairing.address(info, " 10.0.0.23 ")
        assertEquals("10.0.0.23", moved.wifiEndpoint?.host)
        assertEquals(info.pin, moved.pin)
        assertEquals(info.credential, moved.credential)
        assertEquals(info.device, moved.device)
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
        assertThrows(IllegalArgumentException::class.java) { info.copy(wifiEndpoint = null) }
        assertThrows(IllegalArgumentException::class.java) { info.copy(device = "") }
        assertThrows(IllegalArgumentException::class.java) { SavedPairing.decode(SavedPairing.encode(info) + byteArrayOf(1)) }
        assertThrows(IllegalArgumentException::class.java) { SavedPairing.proof(info, "bad") }
    }
    @Test fun opensEarlierEncryptedWifiAndUsbRecordLayouts() {
        val key = SecretKeySpec(ByteArray(32) { it.toByte() }, "AES")
        val wifi = checkNotNull(info.wifiEndpoint)
        val usb = PcEndpoint("fe80::abcd", 49175)
        for ((primary, wifiKnown, expected) in listOf(
            Triple(wifi, null, info),
            Triple(wifi, true, info.copy(usbEndpoint = usb)),
            Triple(PcEndpoint("fe80::1234", 49174), false, info.copy(wifiEndpoint = null, usbEndpoint = usb))
        )) {
            // Serialize the former on-disk layout independently of the current writer.
            val plain = ByteArrayOutputStream().also { bytes ->
                DataOutputStream(bytes).use { out ->
                    out.writeInt(if (wifiKnown == null) 2 else 4)
                    out.writeUTF(primary.host)
                    out.writeInt(primary.port)
                    out.writeUTF(info.pin)
                    out.writeUTF(info.credential)
                    out.writeUTF(info.device)
                    if (wifiKnown != null) {
                        out.writeBoolean(wifiKnown)
                        out.writeUTF(usb.host)
                        out.writeInt(usb.port)
                    }
                }
            }.toByteArray()
            val iv = ByteArray(12) { it.toByte() }
            val cipher = Cipher.getInstance("AES/GCM/NoPadding")
            cipher.init(Cipher.ENCRYPT_MODE, key, GCMParameterSpec(128, iv))
            cipher.updateAAD("DriveBench paired PC v2".toByteArray())
            assertEquals(listOf(expected), SavedPairing.openAll(iv + cipher.doFinal(plain), key))
        }
    }

}
