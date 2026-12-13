package com.drivebench.controller

import android.net.Network

internal data class DiscoveredPc(val identity: String, val name: String, val host: String, val port: Int,
    val compatible: Boolean, val transport: ConnectionTransport = ConnectionTransport.WIFI,
    val wifiNetwork: Network? = null, val usbInterface: UsbInterface? = null) {
    val key get() = ConnectionRowKey(identity, transport)
}

internal data class ConnectionRowKey(val identity: String, val transport: ConnectionTransport)

/** Bounded untrusted directory; it has no credential or authentication authority. Main thread only. */
internal class DiscoveryCatalog {
    private val entries = linkedMapOf<String, DiscoveredPc>()
    var generation = 0L; private set
    fun reset(): Long { entries.clear(); return ++generation }
    fun update(ticket: Long, service: String, host: String, port: Int, txt: Map<String, ByteArray?>): Boolean {
        if (ticket != generation || service.length !in 1..255 || port !in 1024..65535 ||
            txt.keys != setOf("id", "pv", "auth", "name")) return false
        if (service !in entries && entries.size >= 32) return false
        val id = txt["id"]?.takeIf { it.size == 64 }?.toString(Charsets.US_ASCII)?.lowercase() ?: return false
        if (!id.matches(Regex("[0-9a-f]{64}"))) return false
        try { PcEndpoint(host, port).validated(ConnectionTransport.WIFI) }
        catch (_: IllegalArgumentException) { return false }
        val bytes = txt["name"]?.takeIf { it.size <= 192 } ?: return false
        val name = bytes.toString(Charsets.UTF_8).filter { !it.isISOControl() &&
            Character.getType(it) != Character.FORMAT.toInt() }.take(48).ifBlank { "DriveBench PC" }
        entries[service] = DiscoveredPc(id, name, host, port,
            txt["pv"]?.contentEquals(byteArrayOf(49)) == true && txt["auth"]?.contentEquals(byteArrayOf(50)) == true)
        return true
    }
    fun lost(ticket: Long, service: String) { if (ticket == generation) entries.remove(service) }
    fun rows(trusted: Set<String>): List<DiscoveredPc> = entries.values.distinctBy { it.identity }
        .sortedWith(compareBy<DiscoveredPc> { it.identity !in trusted }.thenBy { it.name }.thenBy { it.identity })
}
