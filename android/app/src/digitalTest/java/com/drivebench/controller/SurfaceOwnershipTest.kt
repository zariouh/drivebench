package com.drivebench.controller

import android.graphics.Canvas
import android.graphics.SurfaceTexture
import android.os.HandlerThread
import android.os.SystemClock
import android.view.MotionEvent
import android.view.Surface
import android.view.SurfaceHolder
import org.junit.Assert.*
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.RuntimeEnvironment
import org.robolectric.annotation.Config
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit

@RunWith(RobolectricTestRunner::class)
@Config(sdk=[34], qualifiers="mdpi")
class SurfaceOwnershipTest {
    @Test fun inFlightCanvasDrainsBeforeReturnAndOldCallbacksCannotEnterReplacement() {
        for (stage in listOf("acquire","draw","post")) {
            val engine = ControlEngine()
            val pad = ControllerView(RuntimeEnvironment.getApplication(),engine,{true})
            pad.layout(0,0,600,300)
            pad.publishRenderState()
            fun field(name: String) = pad.javaClass.getDeclaredField(name).apply { isAccessible=true }
            field("rendering").setBoolean(pad,true)
            val gate = checkNotNull(field("surfaceAccess").get(pad))
            val entered = CountDownLatch(1)
            val quit = CountDownLatch(1)
            val posted = CountDownLatch(1)
            var accesses = 0
            val texture = SurfaceTexture(0)
            val surface = object : Surface(texture) { override fun isValid() = true }
            fun block(where: String) {
                check(Thread.holdsLock(gate))
                if (where == stage) {
                    entered.countDown()
                    check(quit.await(5,TimeUnit.SECONDS))
                }
            }
            val fake = object : SurfaceHolder by pad.holder {
                override fun getSurface(): Surface { accesses++; return surface }
                override fun lockCanvas(): Canvas {
                    block("acquire")
                    return object : Canvas() {
                        override fun drawColor(color: Int) { block("draw") }
                    }
                }
                override fun unlockCanvasAndPost(canvas: Canvas) {
                    block("post")
                    posted.countDown()
                }
            }
            val frame = pad.javaClass.getDeclaredMethod("drawFrame",Long::class.javaPrimitiveType,SurfaceHolder::class.java)
                .apply { isAccessible=true }.invoke(pad,0L,fake) as Runnable
            val worker = object : HandlerThread("in-flight") {
                override fun run() = frame.run()
                override fun quitSafely(): Boolean {
                    assertTrue(engine.contacts.isEmpty())
                    Thread.currentThread().interrupt()
                    quit.countDown()
                    return true
                }
            }
            field("renderThread").set(pad,worker)
            engine.down(1,Role.STEER,10f,10f)
            worker.start()
            try {
                assertTrue(stage,entered.await(5,TimeUnit.SECONDS))
                pad.surfaceDestroyed(fake)
                assertTrue(Thread.interrupted())
                assertEquals(0L,posted.count)
                frame.run()
                assertEquals(1,accesses)
                for (cycle in 1..2) {
                    pad.surfaceCreated(pad.holder)
                    frame.run()
                    assertEquals(1,accesses)
                    val now = SystemClock.uptimeMillis()
                    fun event(action: Int) {
                        val e = MotionEvent.obtain(now,now,action,50f,50f,0)
                        try { pad.onTouchEvent(e) } finally { e.recycle() }
                    }
                    event(MotionEvent.ACTION_MOVE)
                    assertFalse(engine.hasContacts)
                    event(MotionEvent.ACTION_DOWN)
                    assertTrue(engine.hasContacts)
                    pad.surfaceDestroyed(pad.holder)
                    assertFalse(engine.hasContacts)
                }
            } finally {
                Thread.interrupted()
                quit.countDown()
                worker.join()
                surface.release()
                texture.release()
            }
        }
    }
}
