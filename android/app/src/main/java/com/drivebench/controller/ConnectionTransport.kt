package com.drivebench.controller

import android.os.Build
import android.os.ParcelFileDescriptor
import android.system.Os
import android.system.OsConstants
import java.io.IOException
import java.net.DatagramSocket
import java.net.Inet4Address
import java.net.InetSocketAddress
import java.net.NetworkInterface
import java.net.Socket

internal enum class ConnectionTransport(val label: String) { WIFI("Wi-Fi"), USB("USB") }

internal data class UsbInterface(val name: String, val index: Int, val prefix: Ipv4Prefix) {
    companion object {
        private val tetherName = Regex("(rndis|ncm|usb)[0-9]+")

        fun choose(interfaces: List<UsbInterface>, pc: String): UsbInterface? =
            interfaces.distinct().singleOrNull {
                tetherName.matches(it.name) && it.index > 0 && it.prefix.length in 1..30 &&
                    it.prefix.address != pc && it.prefix.matches(pc)
            }

        fun find(pc: String): UsbInterface? {
            val candidates = NetworkInterface.getNetworkInterfaces()?.toList().orEmpty()
                .filter { tetherName.matches(it.name) && it.isUp }
                .flatMap { iface ->
                    iface.interfaceAddresses.mapNotNull { address ->
                        val ip = address.address as? Inet4Address ?: return@mapNotNull null
                        UsbInterface(iface.name, iface.index, Ipv4Prefix(ip.hostAddress!!, address.networkPrefixLength.toInt()))
                    }
                }
            return choose(candidates, pc)
        }
    }

    fun bind(socket: Socket) {
        requireSupportedAndroid()
        socket.bind(InetSocketAddress(prefix.address, 0))
        pin(ParcelFileDescriptor.fromSocket(socket))
    }

    fun bind(socket: DatagramSocket) {
        requireSupportedAndroid()
        socket.bind(InetSocketAddress(prefix.address, 0))
        pin(ParcelFileDescriptor.fromDatagramSocket(socket))
    }

    private fun requireSupportedAndroid() {
        if (Build.VERSION.SDK_INT < 29) throw IOException("USB requires Android 10 or newer")
    }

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
