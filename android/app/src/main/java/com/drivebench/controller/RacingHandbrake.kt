package com.drivebench.controller

import android.content.SharedPreferences
import android.os.SystemClock
import android.view.MotionEvent

internal const val HANDBRAKE_HEIGHT = 48f
internal const val HANDBRAKE_GAP = 7f

internal enum class HandbrakeVibration { OFF, SINGLE, CONTINUOUS }

internal data class HandbrakeSettings(
    val show: Boolean = true, val key: XboxKey = XboxKey.A, val vibration: HandbrakeVibration = HandbrakeVibration.SINGLE
) {
    fun save(prefs: SharedPreferences) {
        prefs.edit().putBoolean("handbrake_show", show).putString("handbrake_key", key.name)
            .putString("handbrake_vibration_mode", vibration.name).remove("handbrake_vibration").apply()
    }

    companion object {
        val keys = listOf(XboxKey.A, XboxKey.B, XboxKey.X, XboxKey.Y, XboxKey.LB, XboxKey.RB)
        fun load(prefs: SharedPreferences): HandbrakeSettings {
            val name = prefs.getString("handbrake_key", null)
            val mode = when {
                prefs.contains("handbrake_vibration_mode") -> {
                    val saved = prefs.getString("handbrake_vibration_mode", null)
                    HandbrakeVibration.entries.firstOrNull { it.name == saved } ?: HandbrakeVibration.SINGLE
                }
                !prefs.contains("handbrake_vibration") -> HandbrakeVibration.SINGLE
                prefs.getBoolean("handbrake_vibration", false) -> HandbrakeVibration.CONTINUOUS
                else -> HandbrakeVibration.OFF
            }
            return HandbrakeSettings(prefs.getBoolean("handbrake_show", true),
                keys.firstOrNull { it.name == name } ?: XboxKey.A, mode)
        }
    }
}

internal fun handbrakeWidth(mode: DrivingMode, width: Float) =
    if (mode == DrivingMode.GYRO) width else width / 2 - CONTROL_GAP_DP / 2

/** Main-looper only. One wire hold represents the union of direct fingers and a steering slide. */
internal class RacingHandbrake(
    val settings: HandbrakeSettings,
    private val session: () -> SessionCoordinator?,
    private val vibrate: (HandbrakeVibration) -> Unit
) {
    private var offline = false
    private var available = false
    private var steering: Contact? = null
    private var steeringStart = 0L
    private var sliding = false
    private var direct = 0 // Android pointer IDs are 0..31.
    private var owner: SessionCoordinator? = null
    private var ticket = 0L
    var held = false
        private set

    fun update(practice: Boolean, enabled: Boolean) {
        if (!enabled || offline != practice || (owner != null &&
                (owner !== session() || owner?.ownsHandbrake(settings.key, ticket) != true))) {
            cancel()
        }
        offline = practice
        available = enabled
    }

    private fun release() {
        // A level must never turn into a deferred pulse, even between two send slots.
        owner?.digitalFinish(settings.key, ticket, 0, SystemClock.elapsedRealtimeNanos() / 1000, false)
        owner = null
        ticket = 0
        if (held && settings.vibration == HandbrakeVibration.CONTINUOUS) vibrate(HandbrakeVibration.OFF)
        held = false
    }

    fun cancel() {
        steering = null
        sliding = false
        direct = 0
        release()
    }

    fun dispatch(event: MotionEvent, action: TouchAction, engine: ControlEngine, density: Float,
                 width: Float, top: Float, stamp: Long, now: Long) {
        if (action == TouchAction.DOWN) cancel()
        if (!available || engine.paused || stamp == 0L || action == TouchAction.CANCEL ||
            action == TouchAction.OUTSIDE || action == TouchAction.UP) {
            cancel()
            return
        }
        val down = action == TouchAction.DOWN || action == TouchAction.POINTER_DOWN
        val changed = event.actionIndex
        val steer = engine.contactFor(Role.STEER)
        if (steering !== steer) {
            steering = null
            sliding = false
            if (down && steer != null && steer.id == event.getPointerId(changed)) {
                steering = steer
                steeringStart = stamp
            }
        }
        val steeringId = steering?.id ?: -1
        var edgeUs = stamp
        var remaining = 0
        for (i in 0 until event.pointerCount) {
            if (action == TouchAction.POINTER_UP && i == changed) continue
            val id = event.getPointerId(i)
            val bit = 1 shl id
            val freshDown = down && i == changed
            if (id != steeringId && direct and bit == 0 && !freshDown) continue
            val x = event.getX(i) / density
            val y = event.getY(i) / density
            val inside = x >= 0 && x < width && y >= top
            if (id == steeringId) {
                // A batch can end in the gap after crossing either threshold. Only the
                // last decisive sample counts. Never replay intermediate presses.
                when {
                    y >= top -> sliding = inside
                    y <= top - HANDBRAKE_GAP -> sliding = false
                    else -> for (h in event.historySize - 1 downTo 0) {
                        val previousY = event.getHistoricalY(i, h) / density
                        if (previousY > top - HANDBRAKE_GAP && previousY < top) continue
                        val previousX = event.getHistoricalX(i, h) / density
                        edgeUs = stamp - (event.eventTime - event.getHistoricalEventTime(h)) * 1000
                        sliding = previousY >= top && previousX >= 0 && previousX < width &&
                            now - edgeUs in 0L until 40_000L
                        break
                    }
                }
            } else if (inside) {
                remaining = remaining or bit
            }
        }
        direct = remaining
        if (direct == 0 && !sliding) {
            if (held) release()
        } else if (!held) {
            if (!offline) {
                val current = session() ?: return cancel()
                ticket = current.digitalDown(settings.key, DigitalGesture.HOLD,
                    if (direct != 0) stamp else edgeUs, now, if (direct != 0) stamp else steeringStart)
                if (ticket == 0L) return cancel()
                owner = current
            }
            held = true
        }
    }

    fun engagementFeedback() {
        if (settings.vibration != HandbrakeVibration.OFF) vibrate(settings.vibration)
    }
}
