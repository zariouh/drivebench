package com.drivebench.controller

import android.net.ConnectivityManager
import android.net.LinkProperties
import android.net.Network
import android.net.NetworkCapabilities
import android.net.NetworkRequest
import android.os.AsyncTask

/** One set of callbacks and at most one active request per Wi-Fi connection attempt. */
@Suppress("DEPRECATION")
internal class WifiConnectionMonitoring(
    private val manager: ConnectivityManager,
    private val trace: ConnectionTrace,
    private val changed: () -> Unit,
    private val selectedRemoved: (WifiConnectionMonitoring, Network) -> Unit
) {
    private val registrations = ArrayList<ConnectivityManager.NetworkCallback>(3)
    @Volatile private var closed = false
    @Volatile private var selected: Network? = null
    // Capabilities callbacks for each registration are serialized by ConnectivityManager.
    private var selectedStatus: String? = null

    private val passive = object : ConnectivityManager.NetworkCallback() {
        override fun onAvailable(network: Network) {
            if (closed) return
            changed()
            if (network == selected) trace.event("Selected Wi-Fi available to passive monitor")
        }

        override fun onCapabilitiesChanged(network: Network, capabilities: NetworkCapabilities) {
            if (closed) return
            changed()
            if (network == selected) reportSelectedCapabilities(capabilities)
        }

        override fun onLinkPropertiesChanged(network: Network, properties: LinkProperties) {
            if (!closed) changed()
        }

        override fun onLost(network: Network) {
            if (closed) return
            changed()
            if (network != selected) return
            trace.event("Selected Wi-Fi left passive callback")
            // A callback can lose eligibility while the Network remains live. Recheck
            // outside its dispatch and leave genuine I/O failures to existing deadlines.
            AsyncTask.THREAD_POOL_EXECUTOR.execute {
                if (closed || network != selected) return@execute
                val removed = runCatching {
                    manager.getNetworkCapabilities(network) == null && manager.getLinkProperties(network) == null &&
                        network !in manager.allNetworks
                }.getOrDefault(false)
                if (closed) return@execute
                if (removed) selectedRemoved(this@WifiConnectionMonitoring, network)
                else trace.event("Selected Wi-Fi still present or removal unconfirmed · sockets retained")
            }
        }
    }

    private val active = object : ConnectivityManager.NetworkCallback() {
        override fun onAvailable(network: Network) {
            if (!closed) trace.event("Active Wi-Fi request satisfied · selected=${network == selected}")
        }

        override fun onLost(network: Network) {
            if (!closed) trace.event("Active Wi-Fi request lost a match · selected=${network == selected}")
        }

        override fun onUnavailable() {
            if (!closed) trace.event("Active local Wi-Fi request unavailable")
        }
    }

    private val defaultRoute = object : ConnectivityManager.NetworkCallback() {
        private var route: Network? = null
        private var reported: String? = null

        override fun onAvailable(network: Network) { route = network; reported = null }

        override fun onCapabilitiesChanged(network: Network, capabilities: NetworkCapabilities) {
            if (closed || route != network) return
            val transport = when {
                capabilities.hasTransport(NetworkCapabilities.TRANSPORT_VPN) -> "VPN"
                capabilities.hasTransport(NetworkCapabilities.TRANSPORT_CELLULAR) -> "cellular"
                capabilities.hasTransport(NetworkCapabilities.TRANSPORT_WIFI) -> "Wi-Fi"
                else -> "other"
            }
            val status = "$transport, validated=${capabilities.hasCapability(NetworkCapabilities.NET_CAPABILITY_VALIDATED)}"
            if (reported != status) {
                reported = status
                trace.event("Default route $status · gameplay sockets stay on selected Wi-Fi")
            }
        }

        override fun onLost(network: Network) {
            if (closed || route != network) return
            route = null
            reported = null
            trace.event("Default route lost · gameplay sockets stay on selected Wi-Fi")
        }
    }

    fun start() {
        val request = localWifi().removeCapability(NetworkCapabilities.NET_CAPABILITY_TRUSTED)
            .removeCapability(NetworkCapabilities.NET_CAPABILITY_NOT_RESTRICTED).build()
        manager.registerNetworkCallback(request, passive)
        registrations.add(passive)
        registerOptional(defaultRoute, "Default-route monitor") { manager.registerDefaultNetworkCallback(defaultRoute) }
    }

    // Called after endpoint-matched selection, before opening the TCP connection.
    fun retain(network: Network) {
        check(!closed && selected == null)
        selected = network
        runCatching { manager.getNetworkCapabilities(network) }.getOrNull()?.let(::reportSelectedCapabilities)
        registerOptional(active, "Active local Wi-Fi request") { manager.requestNetwork(localWifi().build(), active) }
    }

    @Synchronized private fun reportSelectedCapabilities(capabilities: NetworkCapabilities) {
        val status = "internet=${capabilities.hasCapability(NetworkCapabilities.NET_CAPABILITY_INTERNET)}, " +
            "validated=${capabilities.hasCapability(NetworkCapabilities.NET_CAPABILITY_VALIDATED)}"
        if (status != selectedStatus) {
            selectedStatus = status
            trace.event("Selected Wi-Fi capabilities · $status")
        }
    }

    private inline fun registerOptional(callback: ConnectivityManager.NetworkCallback, label: String, register: () -> Unit) {
        try {
            register()
            registrations.add(callback)
            trace.event("$label acquired")
        } catch (error: RuntimeException) {
            trace.event("$label unavailable (${error.javaClass.simpleName})")
        }
    }

    fun close() {
        closed = true
        for (callback in registrations.asReversed()) {
            try {
                manager.unregisterNetworkCallback(callback)
                if (callback === active) trace.event("Active local Wi-Fi request released")
            } catch (error: RuntimeException) {
                trace.event("Wi-Fi callback cleanup reported ${error.javaClass.simpleName}")
            }
        }
        registrations.clear()
    }

    private fun localWifi(): NetworkRequest.Builder = NetworkRequest.Builder()
        .addTransportType(NetworkCapabilities.TRANSPORT_WIFI)
        .addCapability(NetworkCapabilities.NET_CAPABILITY_NOT_VPN)
        .removeCapability(NetworkCapabilities.NET_CAPABILITY_INTERNET)
}
