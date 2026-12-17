package com.drivebench.controller

import android.os.Build
import android.os.SystemClock
import android.view.MotionEvent
import android.view.View

/** Attach to one digital child of a split-motion ViewGroup. Never forwards events to the pad. */
internal class DigitalTouchTarget(
    private val key: XboxKey,
    private val gesture: DigitalGesture,
    private val session: () -> SessionCoordinator?
) : View.OnTouchListener, View.OnAttachStateChangeListener {
    private var owner: SessionCoordinator? = null
    private var pointer = -1
    private var ticket = 0L

    private var pageBoundaryMs = -1L

    fun enterPage(visible: Boolean, uptimeMs: Long) {
        pageBoundaryMs = if (visible) uptimeMs else Long.MAX_VALUE
    }

    fun bind(view: View) {
        view.setOnTouchListener(this)
        view.addOnAttachStateChangeListener(this)
    }

    private fun finish(view: View, stamp: Long, now: Long, completed: Boolean) {
        owner?.digitalFinish(key, ticket, stamp, now, completed)
        owner = null
        pointer = -1
        ticket = 0
        view.isPressed = false
    }

    fun cancel(view: View) = finish(view, 0, SystemClock.elapsedRealtimeNanos() / 1000, false)
    override fun onViewDetachedFromWindow(v: View) = cancel(v)
    override fun onViewAttachedToWindow(v: View) = Unit

    override fun onTouch(v: View, e: MotionEvent): Boolean {
        // No gesture can transfer across rows, including a delayed DOWN, UP or
        // CANCEL from an earlier visit. Same-millisecond ordering is ambiguous.
        if (e.eventTime <= pageBoundaryMs) return true
        // Split dispatch can deliver a MOVE here for every pad sample.
        // Movement only cancels a ticket. It never supplies a press timestamp.
        if (e.actionMasked == MotionEvent.ACTION_MOVE) {
            val i = e.findPointerIndex(pointer)
            if (i < 0 || !inside(v, e, i)) cancel(v)
            return true
        }
        val now = SystemClock.elapsedRealtimeNanos() / 1000
        val stamp = InputEventTime.positiveElapsedUs(e.eventTime, SystemClock.uptimeMillis(), now)
        when (e.actionMasked) {
            MotionEvent.ACTION_DOWN, MotionEvent.ACTION_POINTER_DOWN -> {
                // A retired finger can still be routed to this child after a round trip.
                if (e.actionMasked == MotionEvent.ACTION_POINTER_DOWN && owner != null) return true
                if (owner != null) finish(v, 0, now, false)
                val current = session() ?: return true
                ticket = current.digitalDown(key, gesture, stamp, now)
                if (ticket != 0L) {
                    pointer = e.getPointerId(e.actionIndex)
                    owner = current
                    v.isPressed = true
                }
            }
            MotionEvent.ACTION_CANCEL, MotionEvent.ACTION_OUTSIDE -> finish(v, 0, now, false)
            MotionEvent.ACTION_UP, MotionEvent.ACTION_POINTER_UP -> {
                val i = e.actionIndex
                if (e.getPointerId(i) == pointer) {
                    val cancelled = Build.VERSION.SDK_INT >= 33 && e.flags and MotionEvent.FLAG_CANCELED != 0
                    finish(v, stamp, now, !cancelled && inside(v, e, i))
                } else if (e.actionMasked == MotionEvent.ACTION_UP) finish(v, 0, now, false)
            }
        }
        return true
    }

    private fun inside(v: View, e: MotionEvent, i: Int) =
        e.getX(i) >= 0 && e.getX(i) < v.width && e.getY(i) >= 0 && e.getY(i) < v.height
}
