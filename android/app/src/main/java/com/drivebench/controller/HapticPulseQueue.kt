package com.drivebench.controller

import java.util.concurrent.atomic.AtomicBoolean
import java.util.concurrent.atomic.AtomicLong
import java.util.concurrent.atomic.AtomicReference

/** Single coalesced request. post must enqueue on the dedicated haptic worker. */
class HapticPulseQueue(private val clock: () -> Long, private val post: (Runnable) -> Boolean,
                       private val play: (() -> Boolean) -> Unit) {
    private data class Request(val generation: Long,val createdMs: Long)
    private val pending=AtomicReference<Request?>(null)
    private val scheduled=AtomicBoolean(false)
    private val closed=AtomicBoolean(false)
    private val generation=AtomicLong(0)

    fun request() {
        if(closed.get()) return
        pending.set(Request(generation.get(),clock()))
        schedule()
    }
    fun invalidate() { generation.incrementAndGet();pending.set(null) }
    fun close() { closed.set(true);invalidate() }
    private fun schedule() {
        if(closed.get() || !scheduled.compareAndSet(false,true)) return
        try {
            if(!post(Runnable { drain() })) { pending.set(null);scheduled.set(false) }
        } catch(_: RuntimeException) { pending.set(null);scheduled.set(false) }
    }
    private fun drain() {
        try {
            val request=pending.getAndSet(null) ?: return
            val current={ !closed.get() && generation.get()==request.generation &&
                clock()-request.createdMs in 0..MAX_AGE_MS }
            if(current()) play(current)
        } catch(_: RuntimeException) {
            // Optional tactile feedback must not take down its worker or the controls.
        } finally {
            scheduled.set(false)
            if(pending.get()!=null) schedule()
        }
    }
    companion object { const val MAX_AGE_MS=40L }
}
