package com.drivebench.controller

import android.net.Network

internal sealed interface ReconnectBinding {
    val transport: ConnectionTransport

    data class Wifi(val network: Network) : ReconnectBinding {
        override val transport get() = ConnectionTransport.WIFI
    }

    data class Usb(val scope: UsbInterface) : ReconnectBinding {
        override val transport get() = ConnectionTransport.USB
    }
}

internal data class ReconnectRoute(val pin: String, val endpoint: PcEndpoint, val binding: ReconnectBinding) {
    val transport get() = binding.transport
}

internal fun DiscoveredPc.wifiRoute(): ReconnectRoute? =
    wifi?.takeIf { compatible }?.let { ReconnectRoute(identity, PcEndpoint(host, port), ReconnectBinding.Wifi(it)) }

internal fun usbDiscoveryScopes(bindings: List<UsbInterface>, saved: PcEndpoint?): List<UsbInterface> {
    val preferred = saved?.let { UsbInterface.choose(bindings, it.host) }
    val adapter = preferred?.index ?: bindings.map { it.index }.distinct().singleOrNull() ?: return emptyList()
    val scoped = bindings.filter { it.index == adapter }
    val ipv4 = scoped.filterNot { it.linkLocal }.singleOrNull()
    val ipv6 = scoped.filter { it.linkLocal }.singleOrNull()
    return if (preferred == null) listOfNotNull(ipv4, ipv6)
        else listOfNotNull(preferred, if (preferred.linkLocal) ipv4 else ipv6)
}
