package com.drivebench.controller

import android.net.ConnectivityManager
import android.net.Network
import android.net.NetworkCapabilities
import android.os.Build
import android.os.ParcelFileDescriptor
import android.system.Os
import android.system.OsConstants
import java.io.IOException
import java.net.DatagramSocket
import java.net.Inet4Address
import java.net.Inet6Address
import java.net.InetAddress
import java.net.InetSocketAddress
import java.net.NetworkInterface
import java.net.Socket

internal enum class ConnectionTransport(val label: String) {
    WIFI("Wi-Fi"), USB("USB");

    fun acceptsPeer(link: String): Boolean = when (this) {
        WIFI -> link.isEmpty() || link == "wifi" // Receivers before USB negotiation omit the field.
        USB -> link == "usb"
    }
}

internal class EndpointValidationException(message: String) : IllegalArgumentException(message)

internal data class PcEndpoint(val host: String, val port: Int) {
    fun validated(transport: ConnectionTransport): PcEndpoint {
        if (port !in 1024..65535) throw EndpointValidationException("Use a valid Receiver port")
        if (transport == ConnectionTransport.USB && usbLinkLocal(host) != null) return this
        val ip = Ipv4.number(host)
        if (ip == null || !(ip ushr 24 == 10L || ip ushr 20 == 0xAC1L || ip ushr 16 == 0xC0A8L))
            throw EndpointValidationException(if (transport == ConnectionTransport.USB)
                "Use a private IPv4 or unscoped link-local IPv6 USB address" else "Use a private IPv4 Wi-Fi address")
        return this
    }

    override fun toString(): String = if (':' in host) "[$host]:$port" else "$host:$port"
}

/** Accept only numeric, unscoped link-local unicast. Zone identifiers belong to each endpoint. */
internal fun usbLinkLocal(host: String): Inet6Address? {
    if (':' !in host || host.length > 39 || host.any { it !in "0123456789abcdefABCDEF:" }) return null
    return runCatching { InetAddress.getByName(host) as? Inet6Address }.getOrNull()?.takeIf { it.isLinkLocalAddress }
}

internal data class UsbInterface(val name: String, val index: Int, val prefix: Ipv4Prefix) {
    companion object {
        internal fun tetherName(name: String): Boolean {
            val start = when {
                name.startsWith("rndis") -> 5
                name.startsWith("ncm") || name.startsWith("usb") -> 3
                else -> return false
            }
            for (i in start until name.length) if (name[i] !in '0'..'9') return false
            return name.length > start
        }

        fun choose(interfaces: List<UsbInterface>, pc: String): UsbInterface? {
            val peer = usbLinkLocal(pc)
            return interfaces.distinct().singleOrNull {
                tetherName(it.name) && it.index > 0 && if (peer == null)
                    it.prefix.length in 1..30 && it.prefix.address != pc && it.prefix.matches(pc)
                else usbLinkLocal(it.prefix.address)?.let { local -> local != peer } == true
            }
        }

        fun discoveryBindings(): List<UsbInterface> = buildList {
            val interfaces = NetworkInterface.getNetworkInterfaces() ?: return@buildList
            while (interfaces.hasMoreElements()) {
                val iface = interfaces.nextElement()
                if (!tetherName(iface.name) || !iface.isUp || iface.index <= 0) continue
                for (binding in iface.interfaceAddresses) {
                    val ip = binding.address
                    val length = binding.networkPrefixLength.toInt()
                    if (!(ip is Inet4Address && length in 1..30 || ip is Inet6Address && ip.isLinkLocalAddress)) continue
                    val host = ip.hostAddress?.substringBefore('%') ?: continue
                    add(UsbInterface(iface.name, iface.index, Ipv4Prefix(host, length)))
                }
            }
        }.distinct()

        fun find(pc: String, discover: Boolean = false, expected: UsbInterface? = null): UsbInterface? =
            Lookup(pc).find(discover, expected)
    }

    // Only the numeric destination is stable. Recheck all live candidates for ambiguity.
    class Lookup(private val pc: String) {
        private val peer = usbLinkLocal(pc)

        fun find(discover: Boolean = false, expected: UsbInterface? = null): UsbInterface? {
            val interfaces = NetworkInterface.getNetworkInterfaces() ?: return null
            var matched: UsbInterface? = null
            var ambiguous = false
            var fallback: UsbInterface? = null
            var fallbackAmbiguous = false
            while (interfaces.hasMoreElements()) {
                val iface = interfaces.nextElement()
                if (!tetherName(iface.name) || !iface.isUp) continue
                for (binding in iface.interfaceAddresses) {
                    val ip = binding.address
                    val ipv6 = ip is Inet6Address && ip.isLinkLocalAddress
                    if (ip !is Inet4Address && !ipv6 || ipv6 != (peer != null)) continue
                    val host = ip.hostAddress?.substringBefore('%') ?: continue
                    val length = binding.networkPrefixLength.toInt()
                    val same = expected != null && expected.name == iface.name && expected.index == iface.index &&
                        expected.prefix.address == host && expected.prefix.length == length
                    val prefix = if (same) expected!!.prefix else Ipv4Prefix(host, length)
                    val allowed = iface.index > 0 && if (peer == null)
                        length in 1..30 && host != pc && prefix.matches(pc)
                    else ip != peer
                    if (!allowed && !discover) continue
                    val candidate = if (same) expected!! else UsbInterface(iface.name, iface.index, prefix)
                    if (allowed) {
                        if (matched == null) matched = candidate
                        else if (matched != candidate) ambiguous = true
                    }
                    if (discover) {
                        if (fallback == null) fallback = candidate
                        else if (fallback != candidate) fallbackAmbiguous = true
                    }
                }
            }
            return if (matched != null && !ambiguous) matched
                else if (discover && !fallbackAmbiguous) fallback else null
        }
    }

    val linkLocal get() = ':' in prefix.address

    fun endpoint(host: String, port: Int): InetSocketAddress =
        if (linkLocal) {
            val address = usbLinkLocal(host) ?: throw IOException("USB IPv6 peer is not a local link address")
            InetSocketAddress(Inet6Address.getByAddress(null, address.address, index), port)
        } else InetSocketAddress(host, port)

    fun verifyScope(endpoint: java.net.SocketAddress?) {
        val peer = (endpoint as? InetSocketAddress)?.address as? Inet6Address
        if (peer?.isLinkLocalAddress != true || peer.scopeId != index)
            throw IOException("The connected USB socket does not have the selected IPv6 scope")
    }

    fun bind(socket: Socket, network: Network?) {
        if (network != null) network.bindSocket(socket)
        socket.bind(endpoint(prefix.address, 0))
        if (!linkLocal && network == null) {
            if (Build.VERSION.SDK_INT < 29) throw IOException("Use the USB IPv6 link-local adapter with this Android version")
            pin(ParcelFileDescriptor.fromSocket(socket))
        }
    }

    fun bind(socket: DatagramSocket, network: Network?) {
        if (network != null) network.bindSocket(socket)
        socket.bind(endpoint(prefix.address, 0))
        if (!linkLocal && network == null) {
            if (Build.VERSION.SDK_INT < 29) throw IOException("Use the USB IPv6 link-local adapter with this Android version")
            pin(ParcelFileDescriptor.fromDatagramSocket(socket))
        }
    }

    @androidx.annotation.RequiresApi(29)
    private fun pin(descriptor: ParcelFileDescriptor?) {
        // Linux UAPI SO_BINDTOIFINDEX. This is a kernel-enforced device binding for both RX and TX.
        // Java source-address binding alone does not pin egress. Fail before sending if unavailable.
        val bindToIfIndex = 62
        try {
            checkNotNull(descriptor).use {
                Os.setsockoptInt(it.fileDescriptor, OsConstants.SOL_SOCKET, bindToIfIndex, index)
            }
        } catch (error: Exception) {
            throw IOException("Android could not bind this socket to the USB adapter", error)
        }
    }
}

@Suppress("DEPRECATION")
internal fun ConnectivityManager.usbNetwork(usb: UsbInterface): Network? {
    if (Build.VERSION.SDK_INT < 31) return null
    return allNetworks.singleOrNull { network ->
        val caps = getNetworkCapabilities(network) ?: return@singleOrNull false
        if (!caps.hasTransport(NetworkCapabilities.TRANSPORT_USB) ||
            caps.hasTransport(NetworkCapabilities.TRANSPORT_VPN) ||
            caps.hasTransport(NetworkCapabilities.TRANSPORT_WIFI) ||
            caps.hasTransport(NetworkCapabilities.TRANSPORT_CELLULAR)) return@singleOrNull false
        val properties = getLinkProperties(network) ?: return@singleOrNull false
        properties.interfaceName == usb.name && properties.linkAddresses.any {
            it.address.hostAddress == usb.prefix.address && it.prefixLength == usb.prefix.length
        }
    }
}
