package com.drivebench.controller

import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.app.Service
import android.content.Context
import android.content.Intent
import android.content.pm.ServiceInfo
import android.os.Build
import android.os.Handler
import android.os.IBinder
import android.os.Looper
import androidx.core.content.ContextCompat

/** Process-local handoff between the cockpit and the started service. All calls are on the main thread. */
internal object PhoneConnection {
    val latency = AndroidLatencyTrace()
    val gyro = GyroSteering()
    var mode = DrivingMode.TOUCH
    private var link: PhoneLink? = null
    private var pending: (PhoneLink.() -> Unit)? = null

    fun link(context: Context): PhoneLink =
        link ?: PhoneLink(context.applicationContext, latency).also { link = it }

    fun start(context: Context, connect: PhoneLink.() -> Unit): Boolean {
        val phone = link(context)
        if (pending != null || !phone.view.offlinePractice) return false
        pending = connect
        return try {
            ContextCompat.startForegroundService(context, Intent(context, PhoneConnectionService::class.java))
            true
        } catch (error: RuntimeException) {
            pending = null
            phone.connectionServiceFailed(error)
            false
        }
    }

    fun takeRequest(): (PhoneLink.() -> Unit)? = pending.also { pending = null }
}

class PhoneConnectionService : Service() {
    private companion object {
        const val CHANNEL = "receiver_connection"
        const val NOTIFICATION_ID = 1
        const val DISCONNECT = "com.drivebench.controller.DISCONNECT"
        const val PENDING_FLAGS = PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT
    }

    private val handler = Handler(Looper.getMainLooper())
    private val link get() = PhoneConnection.link(this)
    private val notifications get() = getSystemService(NotificationManager::class.java)
    private var startId = 0
    private var lastStatus = 0
    private val update = object : Runnable {
        override fun run() {
            if (!link.connectionActive) {
                stopSelfResult(startId)
                return
            }
            val status = if (link.view.connected) R.string.connection_notification_connected
                else R.string.connection_notification_pairing
            if (status != lastStatus) {
                lastStatus = status
                if (notifications.areNotificationsEnabled()) notifications.notify(NOTIFICATION_ID, notification(status))
            }
            handler.postDelayed(this, 500)
        }
    }

    override fun onBind(intent: Intent?): IBinder? = null

    override fun onStartCommand(intent: Intent?, flags: Int, id: Int): Int {
        startId = id
        handler.removeCallbacks(update)
        if (intent?.action == DISCONNECT) {
            PhoneConnection.takeRequest()
            link.disconnectAfterRelease()
            update.run()
            return START_NOT_STICKY
        }
        val connect = PhoneConnection.takeRequest()
        if (connect != null) {
            try {
                notifications.createNotificationChannel(NotificationChannel(CHANNEL,
                    getString(R.string.connection_notification_channel), NotificationManager.IMPORTANCE_LOW))
                lastStatus = R.string.connection_notification_pairing
                val initial = notification(lastStatus)
                if (Build.VERSION.SDK_INT >= 29)
                    startForeground(NOTIFICATION_ID, initial, ServiceInfo.FOREGROUND_SERVICE_TYPE_CONNECTED_DEVICE)
                else startForeground(NOTIFICATION_ID, initial)
                connect(link)
            } catch (error: RuntimeException) {
                link.serviceStopped()
                link.connectionServiceFailed(error)
            }
        }
        update.run()
        return START_NOT_STICKY
    }

    override fun onTaskRemoved(rootIntent: Intent?) {
        handler.removeCallbacks(update)
        PhoneConnection.takeRequest()
        // Closing transport disarms the Receiver on EOF. The existing source
        // lease still bounds output if the network cannot deliver the close.
        link.dismissTask()
        stopForeground(STOP_FOREGROUND_REMOVE)
        stopSelf()
        super.onTaskRemoved(rootIntent)
    }

    override fun onDestroy() {
        handler.removeCallbacks(update)
        link.serviceStopped()
        stopForeground(STOP_FOREGROUND_REMOVE)
        super.onDestroy()
    }

    private fun notification(status: Int): Notification {
        val open = PendingIntent.getActivity(this, 0, Intent(this, MainActivity::class.java)
            .addFlags(Intent.FLAG_ACTIVITY_CLEAR_TOP or Intent.FLAG_ACTIVITY_SINGLE_TOP), PENDING_FLAGS)
        val disconnect = PendingIntent.getService(this, 1,
            Intent(this, PhoneConnectionService::class.java).setAction(DISCONNECT), PENDING_FLAGS)
        return Notification.Builder(this, CHANNEL)
            .setSmallIcon(R.drawable.ic_mark)
            .setContentTitle(getString(R.string.connection_notification_channel))
            .setContentText(getString(status) + " · " + link.transport.label)
            .setContentIntent(open)
            .setOngoing(true)
            .setOnlyAlertOnce(true)
            .addAction(Notification.Action.Builder(null, getString(R.string.connection_notification_disconnect), disconnect).build())
            .build()
    }
}
