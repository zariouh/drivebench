package com.drivebench.controller

import android.net.Network
import android.os.SystemClock
import java.net.DatagramPacket
import java.net.Inet6Address
import java.net.InetAddress
import java.net.InetSocketAddress
import java.net.MulticastSocket
import java.net.NetworkInterface
import java.net.SocketTimeoutException
import java.security.MessageDigest
import java.security.SecureRandom
import java.util.Base64
import javax.crypto.Mac
import javax.crypto.spec.SecretKeySpec

/** A bounded, connection-time query over the already selected tethering interface. */
internal object UsbEndpointDiscovery {
    private const val port = 49176
    private val encoder = Base64.getUrlEncoder().withoutPadding()

    fun find(saved: TrustedPc, usb: UsbInterface, network: Network?, continueAttempt: () -> Boolean): PcEndpoint? {
        if (!continueAttempt()) return null
        val nonce = encoder.encodeToString(ByteArray(32).also { SecureRandom().nextBytes(it) })
        val query = "DBUSB1 ${saved.device} $nonce".toByteArray(Charsets.US_ASCII)
        val group = if (usb.linkLocal) Inet6Address.getByAddress(null, InetAddress.getByName("ff12::db47").address, usb.index)
            else InetAddress.getByName("239.255.77.47")
        return MulticastSocket(null).use { socket ->
            usb.bind(socket, network)
            socket.networkInterface = NetworkInterface.getByIndex(usb.index) ?: return null
            socket.timeToLive = 1
            if (!continueAttempt()) return null
            socket.send(DatagramPacket(query, query.size, InetSocketAddress(group, port)))
            val deadline = SystemClock.elapsedRealtime() + 650
            val reply = DatagramPacket(ByteArray(160), 160)
            while (continueAttempt()) {
                val remaining = deadline - SystemClock.elapsedRealtime()
                if (remaining <= 0) break
                socket.soTimeout = remaining.toInt()
                reply.length = reply.data.size
                try { socket.receive(reply) } catch (_: SocketTimeoutException) { break }
                val endpoint = verify(saved, nonce, reply.address,
                    String(reply.data, reply.offset, reply.length, Charsets.US_ASCII))
                if (endpoint != null && UsbInterface.choose(listOf(usb), endpoint.host) == usb) return endpoint
            }
            null
        }
    }

    fun verify(saved: TrustedPc, nonce: String, peer: InetAddress, response: String): PcEndpoint? {
        val parts = response.split(' ')
        if (parts.size != 5 || parts[0] != "DBUSB1" || parts[1] != nonce) return null
        val bytes = peer.address.joinToString("") { "%02x".format(it.toInt() and 255) }
        if (parts[2] != bytes) return null
        val port = parts[3].toIntOrNull()?.takeIf { it in 1024..65535 } ?: return null
        val key = Base64.getUrlDecoder().decode(saved.credential)
        val expected = try {
            val mac = Mac.getInstance("HmacSHA256").apply { init(SecretKeySpec(key, "HmacSHA256")) }
            encoder.encode(mac.doFinal("DriveBench USB endpoint v1\n${saved.pin.lowercase()}\n${saved.device}\n$nonce\n$bytes $port".toByteArray(Charsets.US_ASCII)))
        } finally { key.fill(0) }
        if (!MessageDigest.isEqual(expected, parts[4].toByteArray(Charsets.US_ASCII))) return null
        val host = peer.hostAddress?.substringBefore('%') ?: return null
        return runCatching { PcEndpoint(host, port).validated(ConnectionTransport.USB) }.getOrNull()
    }
}
