package com.drivebench.controller

import android.content.Context
import android.net.ConnectivityManager
import android.net.LinkProperties
import android.net.Network
import android.net.NetworkCapabilities
import android.net.NetworkRequest
import android.os.Build
import android.os.Handler
import android.os.Looper
import java.util.concurrent.Executors

/** Authenticated rendezvous only while the computer picker is visible. */
internal class WiredPcDiscovery(context: Context, private val link: PhoneLink,
    private val changed: (List<DiscoveredPc>) -> Unit) {
    private val connectivity = context.applicationContext.getSystemService(ConnectivityManager::class.java)
    private val handler = Handler(Looper.getMainLooper())
    private var executor: java.util.concurrent.ExecutorService? = null
    @Volatile private var generation = 0L
    private var running = false
    private var scanning = false
    private val scan = Runnable { scan() }
    private val network = object : ConnectivityManager.NetworkCallback() {
        override fun onAvailable(network: Network) = networkChanged()
        override fun onLost(network: Network) = networkChanged()
        override fun onLinkPropertiesChanged(network: Network, properties: LinkProperties) = networkChanged()
    }

    fun start() {
        if (running) return
        running = true
        executor = Executors.newSingleThreadExecutor { work -> Thread(work, "DriveBenchUsbDiscovery") }
        // Older Android releases and some tethering implementations omit a framework USB Network.
        if (Build.VERSION.SDK_INT >= 31) runCatching {
            connectivity.registerNetworkCallback(NetworkRequest.Builder()
                .addTransportType(NetworkCapabilities.TRANSPORT_USB)
                .addCapability(NetworkCapabilities.NET_CAPABILITY_NOT_VPN).build(), network)
        }
        scan()
    }

    fun stop() {
        if (!running) return
        running = false
        generation++
        handler.removeCallbacksAndMessages(null)
        if (Build.VERSION.SDK_INT >= 31) runCatching { connectivity.unregisterNetworkCallback(network) }
        executor?.shutdownNow()
        executor = null
        scanning = false
    }

    fun refresh() {
        if (!running) return
        generation++
        handler.removeCallbacks(scan)
        changed(emptyList())
        if (!scanning) scan()
    }

    private fun networkChanged() { handler.post { refresh() } }

    private fun scan() {
        if (!running || scanning) return
        val worker = executor ?: return
        val ticket = generation
        val saved = link.trustedComputers
        scanning = true
        worker.execute {
            val rows = discover(saved) { generation == ticket && !Thread.currentThread().isInterrupted }
            handler.post {
                if (!running || executor !== worker) return@post
                scanning = false
                if (generation != ticket) scan()
                else {
                    changed(rows)
                    // Also detects a stopped/restarted Receiver or tethering hidden by the framework.
                    handler.postDelayed(scan, 10_000)
                }
            }
        }
    }

    private fun discover(saved: List<TrustedPc>, current: () -> Boolean): List<DiscoveredPc> {
        if (saved.isEmpty() || !current()) return emptyList()
        val ipv6 = runCatching { UsbInterface.find("fe80::", discover = true) }.getOrNull()
        val ipv4 = runCatching { UsbInterface.find("0.0.0.0", discover = true) }.getOrNull()
        val usbNetwork = ipv4?.let { runCatching { link.selectUsbNetwork(it) }.getOrNull() }
        return buildList {
            for (pc in saved) {
                if (!current()) break
                val paths = if (pc.usbEndpoint?.host?.contains(':') == false) listOfNotNull(ipv4, ipv6) else listOfNotNull(ipv6, ipv4)
                for (usb in paths) {
                    if (!current()) break
                    val endpoint = runCatching {
                        UsbEndpointDiscovery.find(pc, usb, if (usb.linkLocal) null else usbNetwork, current)
                    }.getOrNull() ?: continue
                    add(DiscoveredPc(pc.pin.lowercase(), "Saved PC", endpoint.host, endpoint.port, true,
                        ConnectionTransport.USB, usbInterface = usb))
                    break
                }
            }
        }
    }
}
