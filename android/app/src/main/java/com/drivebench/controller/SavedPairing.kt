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

/** A saved reconnect is bound to the QR-verified receiver pin and a random phone identity. */
internal object SavedPairing {
    private val token = Regex("[A-Za-z0-9_-]{43}")
    private val associatedData = "DriveBench paired PC v2".toByteArray(Charsets.UTF_8)

    fun seal(info: PairInfo, key: SecretKey): ByteArray = encrypt(encode(info), key)
    fun open(encrypted: ByteArray, key: SecretKey): PairInfo {
        require(encrypted.size <= 4096)
        val plain = decrypt(encrypted, key)
        return try { decode(plain) } finally { plain.fill(0) }
    }
    fun sealAll(infos: List<PairInfo>, key: SecretKey): ByteArray {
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
    fun openAll(encrypted: ByteArray, key: SecretKey): List<PairInfo> {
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
    fun without(infos: List<PairInfo>, pin: String): List<PairInfo> =
        infos.filterNot { it.pin.equals(pin, ignoreCase = true) }

    fun discovered(infos: List<PairInfo>, pc: DiscoveredPc): PairInfo {
        val trusted = infos.firstOrNull { it.pin.equals(pc.identity, ignoreCase = true) }
            ?: throw IllegalArgumentException("Pair this PC using its QR first")
        require(pc.compatible)
        return trusted.copy(host = pc.host, port = pc.port).also(::checked)
    }

    fun encode(info: PairInfo): ByteArray {
        require(info.resume && token.matches(info.device) && (info.wifiKnown || info.usbEndpoint != null))
        checked(info)
        return ByteArrayOutputStream().also { bytes ->
            DataOutputStream(bytes).use {
                val hasUsb = info.usbEndpoint != null
                it.writeInt(if (hasUsb) 4 else 2)
                it.writeUTF(info.host)
                it.writeInt(info.port)
                it.writeUTF(info.pin)
                it.writeUTF(info.token)
                it.writeUTF(info.device)
                info.usbEndpoint?.let { endpoint ->
                    it.writeBoolean(info.wifiKnown)
                    it.writeUTF(endpoint.host)
                    it.writeInt(endpoint.port)
                }
            }
        }.toByteArray()
    }

    fun decode(bytes: ByteArray): PairInfo {
        require(bytes.size <= 2048)
        return DataInputStream(ByteArrayInputStream(bytes)).use {
            val version = it.readInt()
            require(version == 2 || version == 4)
            var info = PairInfo(it.readUTF(), it.readInt(), it.readUTF(), it.readUTF(), true, it.readUTF())
            if (version == 4) {
                val wifiKnown = it.readBoolean()
                val usbEndpoint = PcEndpoint(it.readUTF(), it.readInt())
                info = info.copy(usbEndpoint = usbEndpoint, wifiKnown = wifiKnown)
            }
            require(it.available() == 0 && token.matches(info.device))
            checked(info)
            info
        }
    }

    fun address(info: PairInfo, address: String): PairInfo {
        val host = address.trim()
        require(Ipv4.number(host) != null) { "Enter a local IPv4 address" }
        return info.copy(host = host).also(::checked)
    }

    private fun checked(info: PairInfo) {
        val link = if (usbLinkLocal(info.host) != null &&
            (!info.wifiKnown || info.usbEndpoint == PcEndpoint(info.host, info.port))) "&link=usb" else ""
        PairInfo.parse("drivebench://pair?v=1&host=${info.host}&port=${info.port}&pin=${info.pin}&token=${info.token}$link")
        info.usbEndpoint?.let {
            PairInfo.parse("drivebench://pair?v=1&host=${it.host}&port=${it.port}&pin=${info.pin}&token=${info.token}&link=usb")
        }
    }

    fun proof(info: PairInfo, nonce: String): String {
        require(info.resume && token.matches(info.device) && token.matches(nonce))
        checked(info)
        val key = Base64.getUrlDecoder().decode(info.token)
        return try {
            val mac = Mac.getInstance("HmacSHA256")
            mac.init(SecretKeySpec(key, "HmacSHA256"))
            val message = "DriveBench reconnect v2\n${info.pin.lowercase()}\n${info.device}\n$nonce"
            Base64.getUrlEncoder().withoutPadding().encodeToString(mac.doFinal(message.toByteArray(Charsets.UTF_8)))
        } finally { key.fill(0) }
    }
}
