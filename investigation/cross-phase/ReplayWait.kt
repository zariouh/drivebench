package com.drivebench.controller

import com.sun.jna.Memory
import com.sun.jna.Native
import com.sun.jna.NativeLibrary
import com.sun.jna.Pointer
import java.util.concurrent.locks.LockSupport

/** Test JVM wait backend. UdpPacing.kt still owns every deadline and send decision. */
internal object ReplayWait {
    private val windows = System.getProperty("os.name").startsWith("Windows")
    private val timer = ThreadLocal<NativeTimer>()

    fun untilRemaining(nanoseconds: Long) {
        if (!windows) {
            LockSupport.parkNanos(nanoseconds)
            return
        }
        var current = timer.get()
        if (current == null) {
            current = NativeTimer()
            timer.set(current)
        }
        current.awaitDeadline(nanoseconds)
    }

    fun backend() = if (windows) "windows-high-resolution-one-shot" else "jvm-park"

    fun retire() {
        timer.get()?.close()
        timer.remove()
    }

    private class NativeTimer : AutoCloseable {
        private val api = NativeLibrary.getInstance("kernel32")
        private val arm = api.getFunction("SetWaitableTimer")
        private val wait = api.getFunction("WaitForSingleObject")
        private val close = api.getFunction("CloseHandle")
        // CREATE_WAITABLE_TIMER_HIGH_RESOLUTION, TIMER_MODIFY_STATE | SYNCHRONIZE.
        private val handle: Pointer = checkNotNull(api.getFunction("CreateWaitableTimerExW")
            .invokePointer(arrayOf(null, null, 2, 0x100002))) { "CreateWaitableTimerExW failed: ${Native.getLastError()}" }
        private val due = Memory(8)
        private val armArgs = arrayOf(handle, due, 0, null, null, 0)
        private val waitArgs = arrayOf(handle, -1)

        fun awaitDeadline(nanoseconds: Long) {
            due.setLong(0, -(nanoseconds + 99) / 100)
            check(arm.invokeInt(armArgs) != 0) { "SetWaitableTimer failed: ${Native.getLastError()}" }
            check(wait.invokeInt(waitArgs) == 0) { "WaitForSingleObject failed: ${Native.getLastError()}" }
        }

        override fun close() {
            try { check(close.invokeInt(arrayOf(handle)) != 0) } finally { due.close() }
        }
    }
}
