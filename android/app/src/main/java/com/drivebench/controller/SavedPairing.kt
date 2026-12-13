package com.drivebench.controller

import java.io.ByteArrayInputStream
import java.io.ByteArrayOutputStream
import java.io.DataInputStream
import java.io.DataOutputStream
import java.util.Base64
import javax.crypto.Mac
import javax.crypto.Cipher
import javax.crypto.SecretKey
import javax.crypto.spec.GCMParameterSpec
import javax.crypto.spec.SecretKeySpec

private val pairingPin = Regex("[0-9a-fA-F]{64}")
private val pairingToken = Regex("[A-Za-z0-9_-]{43}")

internal fun requirePairingPin(value: String) = require(pairingPin.matches(value)) { "Invalid Receiver identity" }
internal fun requirePairingToken(value: String) = require(pairingToken.matches(value)) { "Invalid pairing credential or challenge" }

internal data class TrustedPc(val pin: String, val credential: String, val device: String,
                              val wifiEndpoint: PcEndpoint? = null, val usbEndpoint: PcEndpoint? = null) {
    init {
        requirePairingPin(pin)
        requirePairingToken(credential)
        requirePairingToken(device)
        require(wifiEndpoint != null || usbEndpoint != null)
        wifiEndpoint?.validated(ConnectionTransport.WIFI)
        usbEndpoint?.validated(ConnectionTransport.USB)
    }

    fun endpoint(transport: ConnectionTransport) =
        if (transport == ConnectionTransport.USB) usbEndpoint else wifiEndpoint

    override fun toString() = "TrustedPc(wifi=$wifiEndpoint, usb=$usbEndpoint, credentials=[protected])"
}

internal class PairingRequest private constructor(val endpoint: PcEndpoint, val transport: ConnectionTransport,
                                                  val pin: String, val invitationToken: String, val saved: TrustedPc?) {
    val resume get() = saved != null

    init { endpoint.validated(transport) }

    fun reconnectProof(type: String, authVersion: Int, nonce: String): String {
        require(type == "challenge" && authVersion == 2) { "Receiver did not provide a saved-trust challenge" }
        return SavedPairing.proof(checkNotNull(saved), nonce)
    }

    /** Called after authentication and welcome validation. Replace only this transport's endpoint. */
    fun remember(device: String, credential: String): TrustedPc {
        require(saved == null || device == saved.device) { "Receiver returned another trusted phone identity" }
        return TrustedPc(pin, saved?.credential ?: credential, device,
            wifiEndpoint = if (transport == ConnectionTransport.WIFI) endpoint else saved?.wifiEndpoint,
            usbEndpoint = if (transport == ConnectionTransport.USB) endpoint else saved?.usbEndpoint)
    }

    companion object {
        fun invitation(qr: PairInfo, selected: ConnectionTransport, previous: TrustedPc?): PairingRequest {
            require(qr.transport == selected) { "Pairing QR transport does not match the selected connection" }
            val saved = previous?.takeIf { it.pin.equals(qr.pin, ignoreCase = true) }
            return if (saved == null) PairingRequest(qr.endpoint, selected, qr.pin, qr.token, null)
                else reconnect(saved, qr.endpoint, selected)
        }

        fun reconnect(saved: TrustedPc, endpoint: PcEndpoint, transport: ConnectionTransport) =
            PairingRequest(endpoint, transport, saved.pin, "", saved)
    }

    override fun toString() = "PairingRequest(endpoint=$endpoint, transport=$transport, resume=$resume)"
}

/** A saved reconnect is bound to the QR-verified receiver pin and a random phone identity. */
internal object SavedPairing {
    private val associatedData = "DriveBench paired PC v2".toByteArray(Charsets.UTF_8)

    fun seal(info: TrustedPc, key: SecretKey): ByteArray = encrypt(encode(info), key)
    fun open(encrypted: ByteArray, key: SecretKey): TrustedPc {
        require(encrypted.size <= 4096)
        val plain = decrypt(encrypted, key)
        return try { decode(plain) } finally { plain.fill(0) }
    }
    fun sealAll(infos: List<TrustedPc>, key: SecretKey): ByteArray {
        require(infos.size in 1..16 && infos.map { it.pin.lowercase() }.distinct().size == infos.size)
        val plain = ByteArrayOutputStream().also { bytes ->
            DataOutputStream(bytes).use { out ->
                out.writeInt(3); out.writeInt(infos.size)
                infos.forEach { info ->
                    val record = encode(info)
                    try { out.writeInt(record.size); out.write(record) } finally { record.fill(0) }
                }
            }
        }.toByteArray()
        return encrypt(plain, key)
    }
    fun openAll(encrypted: ByteArray, key: SecretKey): List<TrustedPc> {
        val plain = decrypt(encrypted, key)
        return try {
            DataInputStream(ByteArrayInputStream(plain)).use { input ->
                when (input.readInt()) {
                    2, 4 -> listOf(decode(plain))
                    3 -> {
                        val count = input.readInt(); require(count in 1..16)
                        val infos = List(count) {
                            val size = input.readInt(); require(size in 1..2048 && size <= input.available())
                            val record = ByteArray(size); input.readFully(record)
                            try { decode(record) } finally { record.fill(0) }
                        }
                        require(input.available() == 0 && infos.map { it.pin.lowercase() }.distinct().size == count)
                        infos
                    }
                    else -> throw IllegalArgumentException("Unsupported saved trust version")
                }
            }
        } finally { plain.fill(0) }
    }
    private fun encrypt(plain: ByteArray, key: SecretKey): ByteArray = try {
        val cipher = Cipher.getInstance("AES/GCM/NoPadding")
        cipher.init(Cipher.ENCRYPT_MODE, key); cipher.updateAAD(associatedData)
        require(cipher.iv.size == 12)
        cipher.iv + cipher.doFinal(plain)
    } finally { plain.fill(0) }
    private fun decrypt(encrypted: ByteArray, key: SecretKey): ByteArray {
        require(encrypted.size in 29..32768)
        val cipher = Cipher.getInstance("AES/GCM/NoPadding")
        cipher.init(Cipher.DECRYPT_MODE, key, GCMParameterSpec(128, encrypted.copyOfRange(0, 12)))
        cipher.updateAAD(associatedData)
        return cipher.doFinal(encrypted, 12, encrypted.size - 12)
    }
    fun without(infos: List<TrustedPc>, pin: String): List<TrustedPc> =
        infos.filterNot { it.pin.equals(pin, ignoreCase = true) }

    fun discovered(infos: List<TrustedPc>, pc: DiscoveredPc, transport: ConnectionTransport): PairingRequest {
        val trusted = infos.firstOrNull { it.pin.equals(pc.identity, ignoreCase = true) }
            ?: throw IllegalArgumentException("Pair this PC using its QR first")
        require(pc.compatible)
        if (pc.transport != transport) throw EndpointValidationException("Connection row belongs to another transport")
        val endpoint = PcEndpoint(pc.host, pc.port)
        // A changed USB endpoint must have come from a credential-authenticated probe.
        if (transport == ConnectionTransport.USB && pc.usbInterface == null && endpoint != trusted.usbEndpoint)
            throw EndpointValidationException("Refresh USB discovery or scan a USB pairing QR")
        return PairingRequest.reconnect(trusted, endpoint, transport)
    }

    fun encode(info: TrustedPc): ByteArray =
        ByteArrayOutputStream().also { bytes ->
            DataOutputStream(bytes).use {
                val usb = info.usbEndpoint
                val primary = info.wifiEndpoint ?: checkNotNull(usb)
                // Retain the existing v2/v4 format. The v4 primary is a placeholder for USB-only records.
                it.writeInt(if (usb == null) 2 else 4)
                it.writeUTF(primary.host)
                it.writeInt(primary.port)
                it.writeUTF(info.pin)
                it.writeUTF(info.credential)
                it.writeUTF(info.device)
                if (usb != null) {
                    it.writeBoolean(info.wifiEndpoint != null)
                    it.writeUTF(usb.host)
                    it.writeInt(usb.port)
                }
            }
        }.toByteArray()

    fun decode(bytes: ByteArray): TrustedPc {
        require(bytes.size <= 2048)
        return DataInputStream(ByteArrayInputStream(bytes)).use {
            val version = it.readInt()
            require(version == 2 || version == 4)
            val primary = PcEndpoint(it.readUTF(), it.readInt())
            val pin = it.readUTF()
            val credential = it.readUTF()
            val device = it.readUTF()
            val wifiKnown = version == 2 || it.readBoolean()
            val usb = if (version == 4) PcEndpoint(it.readUTF(), it.readInt()) else null
            require(it.available() == 0)
            if (!wifiKnown) primary.validated(ConnectionTransport.USB)
            TrustedPc(pin, credential, device, primary.takeIf { wifiKnown }, usb)
        }
    }

    fun address(info: TrustedPc, address: String): TrustedPc =
        info.copy(wifiEndpoint = wifiAddress(info, address))

    fun wifiAddress(info: TrustedPc, address: String) =
        PcEndpoint(address.trim(), info.wifiEndpoint?.port ?: checkNotNull(info.usbEndpoint).port).validated(ConnectionTransport.WIFI)

    fun proof(info: TrustedPc, nonce: String): String {
        requirePairingToken(nonce)
        val key = Base64.getUrlDecoder().decode(info.credential)
        return try {
            val mac = Mac.getInstance("HmacSHA256")
            mac.init(SecretKeySpec(key, "HmacSHA256"))
            val message = "DriveBench reconnect v2\n${info.pin.lowercase()}\n${info.device}\n$nonce"
            Base64.getUrlEncoder().withoutPadding().encodeToString(mac.doFinal(message.toByteArray(Charsets.UTF_8)))
        } finally { key.fill(0) }
    }
}
