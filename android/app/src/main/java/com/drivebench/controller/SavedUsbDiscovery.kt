package com.drivebench.controller

import android.content.Context
import android.net.ConnectivityManager
import android.net.LinkProperties
import android.net.Network
import android.net.NetworkCapabilities
import android.net.NetworkRequest
import android.os.AsyncTask
import android.os.Build
import android.os.Handler
import android.os.Looper
import android.os.SystemClock

/** Runs only for the visible offline Connect directory. All results belong to one scan generation. */
@Suppress("DEPRECATION")
internal class SavedUsbDiscovery(context: Context, private val saved: () -> List<TrustedPc>,
    private val changed: () -> Unit) {
    private val connectivity = context.getSystemService(ConnectivityManager::class.java)
    private val handler = Handler(Looper.getMainLooper())
    private data class Proof(val route: ReconnectRoute, val expiresAt: Long)
    private val proofs = mutableMapOf<String, Proof>()
    private var active = false
    private var scanning = false
    private var restart = false
    @Volatile private var generation = 0L
    private val scan = Runnable { scan() }
    private val expire = Runnable {
        val removed = proofs.values.removeAll { it.expiresAt <= SystemClock.elapsedRealtime() }
        scheduleExpiry()
        if (removed) changed()
    }
    private val interfaceChanged = Runnable { if (active) refresh() }
    private var callback: ConnectivityManager.NetworkCallback? = null

    fun start() {
        if (active) return
        active = true
        if (Build.VERSION.SDK_INT >= 31) {
            val observer = object : ConnectivityManager.NetworkCallback() {
                private fun notifyChanged() {
                    handler.post {
                        if (callback !== this) return@post
                        handler.removeCallbacks(interfaceChanged)
                        handler.postDelayed(interfaceChanged, 250)
                    }
                }
                override fun onLost(network: Network) = notifyChanged()
                override fun onLinkPropertiesChanged(network: Network, properties: LinkProperties) = notifyChanged()
            }
            val request = NetworkRequest.Builder().addTransportType(NetworkCapabilities.TRANSPORT_USB)
                .addCapability(NetworkCapabilities.NET_CAPABILITY_NOT_VPN).build()
            if (runCatching { connectivity.registerNetworkCallback(request, observer) }.isSuccess) callback = observer
        }
        scan()
    }

    fun stop() {
        active = false
        generation++
        restart = false
        proofs.clear()
        handler.removeCallbacks(scan)
        handler.removeCallbacks(expire)
        handler.removeCallbacks(interfaceChanged)
        callback?.let { runCatching { connectivity.unregisterNetworkCallback(it) } }
        callback = null
    }

    fun refresh() {
        if (!active) return
        generation++
        proofs.clear()
        handler.removeCallbacks(expire)
        handler.removeCallbacks(scan)
        if (scanning) restart = true else scan()
        changed()
    }

    fun route(pin: String): ReconnectRoute? =
        proofs[pin]?.takeIf { it.expiresAt > SystemClock.elapsedRealtime() }?.route

    private fun scan() {
        if (!active) return
        if (scanning) {
            restart = true
            return
        }
        val pcs = saved()
        if (pcs.isEmpty()) return
        scanning = true
        val started = SystemClock.elapsedRealtime()
        val ticket = ++generation
        AsyncTask.THREAD_POOL_EXECUTOR.execute {
            try {
                val bindings = runCatching { UsbInterface.discoveryBindings() }.getOrDefault(emptyList())
                for (pc in pcs) {
                    if (ticket != generation) break
                    val pin = pc.pin.lowercase()
                    val route = discover(pc, pin, bindings, ticket)
                    val seen = SystemClock.elapsedRealtime()
                    handler.post {
                        if (ticket != generation || saved().none { it === pc }) return@post
                        val old = proofs[pin]?.route
                        if (route == null) proofs.remove(pin)
                        else proofs[pin] = Proof(route, seen + 15_000)
                        scheduleExpiry()
                        if (old != route) changed()
                    }
                }
            } finally {
                handler.post {
                    scanning = false
                    if (active) {
                        if (restart) {
                            restart = false
                            scan()
                        } else handler.postDelayed(scan, maxOf(0L, started + 10_000 - SystemClock.elapsedRealtime()))
                    }
                }
            }
        }
    }

    private fun discover(pc: TrustedPc, pin: String, bindings: List<UsbInterface>, ticket: Long): ReconnectRoute? {
        for (scope in usbDiscoveryScopes(bindings, pc.usbEndpoint)) {
            if (ticket != generation) break
            val endpoint = runCatching {
                val network = scope.takeUnless { it.linkLocal }?.let(connectivity::usbNetwork)
                UsbEndpointDiscovery.find(pc, scope, network) { ticket == generation }
            }.getOrNull()
            if (endpoint != null) return ReconnectRoute(pin, endpoint, ReconnectBinding.Usb(scope))
        }
        return null
    }

    private fun scheduleExpiry() {
        handler.removeCallbacks(expire)
        proofs.values.minOfOrNull { it.expiresAt }?.let {
            handler.postDelayed(expire, maxOf(0L, it - SystemClock.elapsedRealtime()))
        }
    }
}
