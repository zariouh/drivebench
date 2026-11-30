package com.drivebench.controller

import android.content.Context
import android.net.wifi.WifiManager
import android.os.Build
import android.os.SystemClock
import android.util.Log

/** Platform adapter for the connection-owned lease. Holds the application context only. */
internal class WifiLatency(context: Context) {
    private companion object {
        const val LOG_TAG = "DriveBenchWifi"
        const val LOCK_TAG = "DriveBench:connection"
    }

    private val app = context.applicationContext
    private val supported = Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q
    private val enabled = BuildConfig.WIFI_LOW_LATENCY
    private val lease = ScopedWifiLease(enabled, supported, ::createLock,
        { SystemClock.elapsedRealtimeNanos() / 1000 }, { Log.i(LOG_TAG, it) })
    fun beginPairing() = lease.beginPairing()
    fun endConnection(reason: String) = lease.endConnection(reason)
    fun retryCleanup() = lease.retryCleanup()
    fun report() = lease.report()

    private fun createLock(): ScopedWifiLease.Lock? {
        if (Build.VERSION.SDK_INT < Build.VERSION_CODES.Q) return null
        val manager = app.getSystemService(WifiManager::class.java) ?: return null
        val request = manager.createWifiLock(WifiManager.WIFI_MODE_FULL_LOW_LATENCY, LOCK_TAG)
        request.setReferenceCounted(false)
        return object : ScopedWifiLease.Lock {
            override val isHeld get() = request.isHeld
            override fun acquire() = request.acquire()
            override fun release() = request.release()
        }
    }
}
