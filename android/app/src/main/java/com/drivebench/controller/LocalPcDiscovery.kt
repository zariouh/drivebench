package com.drivebench.controller

import android.content.Context
import android.net.*
import android.net.nsd.NsdManager
import android.net.nsd.NsdServiceInfo
import android.net.wifi.WifiManager
import android.os.Build
import android.os.Handler
import android.os.Looper
import java.util.concurrent.Executor

/** Visible connection-screen NSD only. No packet loop, polling timer, application socket or credential. */
internal class LocalPcDiscovery(context: Context, private val trusted: () -> Set<String>,
    private val changed: (List<DiscoveredPc>, String) -> Unit) {
    private val app = context.applicationContext
    private val nsd = app.getSystemService(NsdManager::class.java)
    private val connectivity = app.getSystemService(ConnectivityManager::class.java)
    private val handler = Handler(Looper.getMainLooper())
    private val executor = Executor { handler.post(it) }
    private val catalog = DiscoveryCatalog()
    private var active = false
    private var selected: Pair<Network, String>? = null
    private var listener: NsdManager.DiscoveryListener? = null
    private var multicast: WifiManager.MulticastLock? = null
    private var resolving: NsdManager.ResolveListener? = null
    private data class Pending(val key: String, val serial: Long, val info: NsdServiceInfo)
    private val wanted = mutableMapOf<String, Long>()
    private val pending = ArrayDeque<Pending>()
    private val watches = mutableMapOf<String, NsdManager.ServiceInfoCallback>()
    private var serial = 0L
    private val networkCallback = object : ConnectivityManager.NetworkCallback() {
        override fun onAvailable(network: Network) { handler.post { if (active) refreshNetwork() } }
        override fun onLost(network: Network) { handler.post { if (active) refreshNetwork() } }
        override fun onLinkPropertiesChanged(network: Network, properties: LinkProperties) {
            handler.post { if (active) refreshNetwork() }
        }
    }
    fun start() {
        if (active) return
        active = true
        try {
            connectivity.registerNetworkCallback(NetworkRequest.Builder().addTransportType(NetworkCapabilities.TRANSPORT_WIFI)
                .addCapability(NetworkCapabilities.NET_CAPABILITY_NOT_VPN).build(), networkCallback)
            refreshNetwork()
        } catch (_: Exception) { changed(emptyList(), "Discovery unavailable · use saved reconnect, address entry or QR") }
    }
    fun stop() {
        if (!active) return
        active = false
        runCatching { connectivity.unregisterNetworkCallback(networkCallback) }
        stopBrowse(); selected = null
        handler.removeCallbacksAndMessages(null)
    }
    @Suppress("DEPRECATION")
    private fun refreshNetwork() {
        val wifi = connectivity.allNetworks.filter { network ->
            connectivity.getNetworkCapabilities(network)?.let {
                it.hasTransport(NetworkCapabilities.TRANSPORT_WIFI) && !it.hasTransport(NetworkCapabilities.TRANSPORT_VPN)
            } == true
        }.sortedBy { it != connectivity.activeNetwork }.firstOrNull()
        val choice = wifi?.let { it to connectivity.getLinkProperties(it)?.linkAddresses.orEmpty()
            .filter { address -> address.address is java.net.Inet4Address }.joinToString() }
        if (choice == selected && listener != null) return
        stopBrowse(); selected = choice
        if (choice == null) { changed(emptyList(), "Connect to Wi-Fi · QR/manual reconnect remains available"); return }
        val ticket = catalog.generation
        var stopRetried = false
        val browse = object : NsdManager.DiscoveryListener {
            override fun onDiscoveryStarted(type: String) { handler.post {
                if (!active || ticket != catalog.generation) runCatching { nsd.stopServiceDiscovery(this) }
            } }
            override fun onDiscoveryStopped(type: String) {}
            override fun onStartDiscoveryFailed(type: String, error: Int) { handler.post {
                if (active && ticket == catalog.generation) {
                    listener = null
                    releaseMulticast()
                    changed(emptyList(), "Discovery unavailable ($error) · use QR/manual reconnect")
                }
            } }
            override fun onStopDiscoveryFailed(type: String, error: Int) { handler.post {
                if (!stopRetried) { stopRetried = true; runCatching { nsd.stopServiceDiscovery(this) } }
            } }
            override fun onServiceFound(info: NsdServiceInfo) { handler.post {
                if (!active || ticket != catalog.generation || !info.serviceType.trimEnd('.').equals("_drivebench._tcp", ignoreCase = true) ||
                    wanted.size >= 32 || wanted.containsKey(info.serviceName) ||
                    (Build.VERSION.SDK_INT < 34 && pending.size >= 32)) return@post
                val item = Pending(info.serviceName, ++serial, info)
                wanted[item.key] = item.serial
                if (Build.VERSION.SDK_INT >= 34) watch(ticket, item)
                else { pending.addLast(item); resolveNext(ticket) }
            } }
            override fun onServiceLost(info: NsdServiceInfo) { handler.post {
                if (active && ticket == catalog.generation) {
                    wanted.remove(info.serviceName)
                    if (Build.VERSION.SDK_INT >= 34) watches.remove(info.serviceName)?.let {
                        runCatching { nsd.unregisterServiceInfoCallback(it) }
                    }
                    catalog.lost(ticket, info.serviceName); publish()
                }
            } }
        }
        listener = browse
        changed(emptyList(), "Looking for local PCs… · QR/manual reconnect remains available")
        try {
            val needsLock = Build.VERSION.SDK_INT < 33 || android.os.ext.SdkExtensions.getExtensionVersion(Build.VERSION_CODES.TIRAMISU) < 7
            if (needsLock) multicast = app.getSystemService(WifiManager::class.java)
                .createMulticastLock("DriveBenchDiscovery").apply { setReferenceCounted(false); acquire() }
            if (Build.VERSION.SDK_INT >= 33) nsd.discoverServices("_drivebench._tcp", NsdManager.PROTOCOL_DNS_SD,
                choice.first, executor, browse)
            else nsd.discoverServices("_drivebench._tcp", NsdManager.PROTOCOL_DNS_SD, browse)
        } catch (_: Exception) {
            stopBrowse(); changed(emptyList(), "Discovery restricted · use saved reconnect, address entry or QR")
        }
    }
    @androidx.annotation.RequiresApi(34)
    private fun watch(ticket: Long, request: Pending) {
        val callback = object : NsdManager.ServiceInfoCallback {
            override fun onServiceInfoCallbackRegistrationFailed(errorCode: Int) {
                if (ticket == catalog.generation && watches[request.key] === this) {
                    watches.remove(request.key); wanted.remove(request.key)
                }
            }
            override fun onServiceUpdated(info: NsdServiceInfo) {
                if (!active || ticket != catalog.generation || wanted[request.key] != request.serial) return
                if (info.network != null && info.network != selected?.first) return
                val host = info.hostAddresses.firstOrNull { it is java.net.Inet4Address }?.hostAddress.orEmpty()
                catalog.update(ticket, request.key, host, info.port, info.attributes); publish()
            }
            override fun onServiceLost() {
                if (active && ticket == catalog.generation && wanted[request.key] == request.serial) {
                    catalog.lost(ticket, request.key); publish()
                }
            }
            override fun onServiceInfoCallbackUnregistered() {}
        }
        watches[request.key] = callback
        try { nsd.registerServiceInfoCallback(request.info, executor, callback) }
        catch (_: Exception) { watches.remove(request.key); wanted.remove(request.key) }
    }
    @Suppress("DEPRECATION")
    private fun resolveNext(ticket: Long) {
        if (!active || ticket != catalog.generation || resolving != null) return
        var item: Pending? = null
        while (pending.isNotEmpty() && item == null) {
            val next = pending.removeFirst()
            if (wanted[next.key] == next.serial) item = next
        }
        val request = item ?: return
        val callback = object : NsdManager.ResolveListener {
            override fun onResolveFailed(info: NsdServiceInfo, error: Int) { finish(null) }
            override fun onServiceResolved(info: NsdServiceInfo) { finish(info) }
            private fun finish(info: NsdServiceInfo?) { handler.post {
                if (resolving !== this) return@post
                resolving = null
                if (!active || ticket != catalog.generation) { resolveNext(catalog.generation); return@post }
                if (info != null && wanted[request.key] == request.serial) {
                    val host = info.host?.hostAddress.orEmpty()
                    val onWifi = if (Build.VERSION.SDK_INT >= 33) {
                        info.network == null || info.network == selected?.first
                    } else {
                        connectivity.getLinkProperties(selected?.first)?.linkAddresses.orEmpty().any {
                            Ipv4Prefix(it.address.hostAddress.orEmpty(), it.prefixLength).matches(host)
                        }
                    }
                    if (onWifi) {
                        catalog.update(ticket, request.key, host, info.port, info.attributes); publish()
                    }
                }
                resolveNext(ticket)
            } }
        }
        resolving = callback
        try { nsd.resolveService(request.info, callback) }
        catch (_: Exception) { resolving = null; resolveNext(ticket) }
    }
    private fun publish() { changed(catalog.rows(trusted()).map { it.copy(wifiNetwork = selected?.first) },
        "Tap a saved PC to reconnect · TLS verifies its identity") }
    private fun releaseMulticast() {
        val held = multicast; multicast = null
        runCatching { if (held?.isHeld == true) held.release() }
    }
    private fun stopBrowse() {
        catalog.reset(); wanted.clear(); pending.clear()
        listener?.let { runCatching { nsd.stopServiceDiscovery(it) } }; listener = null
        if (Build.VERSION.SDK_INT >= 34) {
            watches.values.forEach { runCatching { nsd.unregisterServiceInfoCallback(it) } }
            resolving?.let { runCatching { nsd.stopServiceResolution(it) } }; resolving = null
        }
        watches.clear()
        // Legacy resolution cannot be cancelled; its eventual callback releases any queued next-network work.
        releaseMulticast()
    }
}
