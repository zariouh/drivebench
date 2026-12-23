package com.drivebench.controller

import android.content.Context
import android.graphics.Bitmap
import android.graphics.Canvas
import android.graphics.Rect
import android.os.SystemClock
import android.view.MotionEvent
import android.view.View
import android.view.ViewGroup
import android.widget.Button
import android.widget.LinearLayout
import androidx.core.view.descendants
import org.junit.Assert.*
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.Robolectric
import org.robolectric.RobolectricTestRunner
import org.robolectric.RuntimeEnvironment
import org.robolectric.annotation.Config
import org.robolectric.annotation.GraphicsMode
import java.io.File

@RunWith(RobolectricTestRunner::class)
@Config(sdk = [34], qualifiers = "w864dp-h390dp-land-xhdpi")
@GraphicsMode(GraphicsMode.Mode.NATIVE)
class DrivingProfileTest {
    private fun ViewGroup.named(name: String) =
        descendants.first { it.contentDescription?.toString() == name }

    private fun View.layoutAt(w: Int, h: Int) {
        measure(View.MeasureSpec.makeMeasureSpec(w, View.MeasureSpec.EXACTLY),
            View.MeasureSpec.makeMeasureSpec(h, View.MeasureSpec.EXACTLY))
        layout(0, 0, w, h)
    }

    private fun View.bounds() = Rect(left, top, right, bottom)

    // Detached native view hierarchy. SurfaceView normally paints to a separate layer.
    private fun capture(host: ViewGroup, name: String, sample: Controls? = null) {
        val dir = System.getenv("DRIVEBENCH_PROFILE_SHOTS") ?: return
        // Single-line TextViews resolve their scroll offsets in the window pre-draw pass.
        host.descendants.forEach { it.viewTreeObserver.dispatchOnPreDraw() }
        val bitmap = Bitmap.createBitmap(host.width, host.height, Bitmap.Config.ARGB_8888)
        val canvas = Canvas(bitmap)
        val root = host.getChildAt(0) as ViewGroup
        root.draw(canvas)
        val pad = root.descendants.filterIsInstance<ControllerView>().single()
        if (sample == null) pad.publishRenderState() else pad.publishRenderState(sample)
        val state = ControllerView::class.java.getDeclaredField("renderState").apply { isAccessible = true }
        canvas.save()
        canvas.translate(pad.left.toFloat(), pad.top.toFloat())
        canvas.clipRect(0, 0, pad.width, pad.height)
        ControllerView::class.java.getDeclaredMethod("drawPad", Canvas::class.java, ControlRenderState::class.java)
            .apply { isAccessible = true }.invoke(pad, canvas, state.get(pad))
        canvas.restore()
        for (i in 1 until host.childCount) {
            val overlay = host.getChildAt(i) as ViewGroup
            overlay.descendants.forEach { it.clearAnimation() }
            overlay.draw(canvas)
        }
        File(dir, "$name.png").outputStream().use { bitmap.compress(Bitmap.CompressFormat.PNG, 100, it) }
    }

    @Test fun touchResumeDoesNotStartMotionWorker() {
        val manager = RuntimeEnvironment.getApplication().getSystemService(android.hardware.SensorManager::class.java)
        org.robolectric.Shadows.shadowOf(manager).addSensor(org.robolectric.shadows.ShadowSensor.newInstance(
            android.hardware.Sensor.TYPE_GAME_ROTATION_VECTOR))
        val old = PhoneConnection.mode
        PhoneConnection.mode = DrivingMode.TOUCH
        val controller = Robolectric.buildActivity(MainActivity::class.java).create().start().resume()
        val field = MainActivity::class.java.getDeclaredField("sensorThread").apply { isAccessible = true }
        try {
            assertNull(field.get(controller.get()))
            val change = MainActivity::class.java.getDeclaredMethod("changeMode", DrivingMode::class.java)
                .apply { isAccessible = true }
            change.invoke(controller.get(), DrivingMode.GYRO)
            assertNotNull(field.get(controller.get()))
            controller.pause()
            assertNull(field.get(controller.get()))
            controller.resume()
            assertNotNull(field.get(controller.get()))
            change.invoke(controller.get(), DrivingMode.TOUCH)
            assertNull(field.get(controller.get()))
        } finally {
            controller.pause().stop().destroy()
            PhoneConnection.mode = old
        }
    }

    @Test fun openingYieldsAndDismissalRetiresOnlyTheOldPanel() {
        val controller = Robolectric.buildActivity(MainActivity::class.java).create()
        val activity = controller.get()
        val main = android.os.Looper.getMainLooper()
        val queue = org.robolectric.Shadows.shadowOf(main)
        val host = activity.findViewById<ViewGroup>(android.R.id.content).getChildAt(0) as ViewGroup
        fun open(): ControlCenterPanel {
            host.named("Control Center").performClick()
            return host.descendants.filterIsInstance<ControlCenterPanel>().single()
        }
        val first = open()
        host.layoutAt(1728, 780)
        assertTrue(first.isClickable)
        assertEquals(0, first.childCount)
        // Queue a dismissal behind the first opening step, before navigation completes.
        android.os.Handler(main).post { first.goBack() }
        queue.idle()
        assertNull(first.parent)
        assertEquals(0, first.childCount)
        val second = open()
        queue.idle()
        host.layoutAt(1728, 780)
        assertEquals(2, second.descendants.filterIsInstance<android.widget.SeekBar>().count())
        val travel = second.named("Travel distance") as android.widget.SeekBar
        travel.progress = 32
        second.named("Pedals").performClick()
        second.named("Steering").performClick()
        queue.idle()
        assertSame(travel, second.named("Travel distance"))
        second.dismiss()
        val third = open()
        queue.idle()
        host.layoutAt(1728, 780)
        assertEquals(32, (third.named("Travel distance") as android.widget.SeekBar).progress)
        assertEquals(72f, activity.getSharedPreferences("controls", Context.MODE_PRIVATE).getFloat("travel", 0f))
        third.descendants.filterIsInstance<android.widget.RadioButton>().single { it.text == "Gyro steering" }.performClick()
        third.named("Pedals").performClick()
        queue.idle()
        assertEquals(1, third.descendants.count { it.contentDescription == "Travel distance" })
        val gyroTravel = third.named("Gyro pedal travel") as android.widget.SeekBar
        gyroTravel.progress = 65
        third.named("Steering").performClick()
        third.descendants.filterIsInstance<android.widget.RadioButton>().single { it.text == "Touch steering" }.performClick()
        assertEquals(32, (third.named("Travel distance") as android.widget.SeekBar).progress)
        third.dismiss()
        val saved = activity.getSharedPreferences("controls", Context.MODE_PRIVATE)
        assertEquals(105f, saved.getFloat("gyro_pedal_travel", 0f))
        assertEquals(72f, saved.getFloat("travel", 0f))
        controller.destroy()
    }

    @Test fun entryReleasesMovementBeforeWorkAndHubOrPauseRetiresOpening() {
        val controller = Robolectric.buildActivity(MainActivity::class.java).create().start().resume()
        val activity = controller.get()
        val host = activity.findViewById<ViewGroup>(android.R.id.content).getChildAt(0) as ViewGroup
        val engine = activity.javaClass.getDeclaredField("engine").apply { isAccessible = true }
            .get(activity) as ControlEngine
        engine.setMode(DrivingMode.TOUCH)
        engine.setPaused(false)
        assertTrue(engine.down(1, Role.STEER, 0f, 0f))
        assertTrue(engine.down(2, Role.PEDALS, 0f, 80f))
        engine.move(1, 40f, 0f)
        engine.move(2, 0f, 0f)
        assertTrue(engine.output().let { it.steering > 0 && it.throttle > 0 })
        host.named("Control Center").performClick()
        val panel = host.descendants.filterIsInstance<ControlCenterPanel>().single()
        assertTrue(engine.contacts.isEmpty())
        assertEquals(Controls.NEUTRAL, engine.output())
        activity.onWindowFocusChanged(false)
        activity.reconnectSavedPc()
        val hub = host.descendants.filterIsInstance<ConnectionHub>().single()
        assertNull(panel.parent)
        hub.dismiss()
        host.named("Control Center").performClick()
        val reopening = host.descendants.filterIsInstance<ControlCenterPanel>().single()
        controller.pause()
        org.robolectric.Shadows.shadowOf(android.os.Looper.getMainLooper()).idle()
        assertNull(reopening.parent)
        assertEquals(0, reopening.childCount)
        assertTrue(engine.contacts.isEmpty())
        controller.stop().destroy()
    }

    private fun withDrivingSession(beforePause: ((ControlEngine, SessionCoordinator) -> Unit)? = null,
                                   check: (MainActivity, PhoneLink, ControlEngine, SessionCoordinator) -> Unit) {
        val controller = Robolectric.buildActivity(MainActivity::class.java).create().start().resume()
        val activity = controller.get()
        fun Any.field(name: String) = javaClass.getDeclaredField(name).apply { isAccessible = true }
        val link = activity.field("link").get(activity) as PhoneLink
        val engine = activity.field("engine").get(activity) as ControlEngine
        // Attach a socket-free session to the real Activity. The detached test window has no focus.
        val field = link.field("current")
        val invitation = PairInfo.parse("drivebench://pair?v=1&host=192.168.1.8&port=49174&pin=" +
            "d".repeat(64) + "&token=" + "F".repeat(43))
        val request = PairingRequest.invitation(invitation, ConnectionTransport.WIFI, null)
        val session = field.type.declaredConstructors.single().apply { isAccessible = true }
            .newInstance(request, null, null, ConnectionTrace(), PauseHistory(), null)
        val state = session.field("state").get(session) as SessionCoordinator
        field.set(link,session)
        try {
            activity.field("inputAvailable").setBoolean(activity,true)
            link.setInteractive(activity,true)
            val now = SystemClock.elapsedRealtimeNanos()/1000
            state.connected(movementAuthority = Any())
            state.ack(ControlAck(false,true,true,1,0,"Ready",true),now-10000)
            state.sending(1,SendPlan(1,false,false),now-10000)
            state.feedback(1,0,now-10000)
            state.plan(PhoneSnapshot(producedUs=now-9000,steeringUs=now-9000,recoveryEpoch=1,
                disabledReason=DisabledReason.ENGINE_PAUSED,movementAuthority=state.view.movementAuthority),
                now-9000,now-10000)
            state.ack(ControlAck(true,true,true,2,1,"Driving",true),now-8000)
            engine.setMode(DrivingMode.TOUCH)
            engine.bindConnection(state.view)
            if (beforePause != null) {
                beforePause(engine,state)
                controller.pause()
            }
            check(activity,link,engine,state)
        } finally {
            field.set(link,null)
            session.javaClass.getDeclaredMethod("close").apply { isAccessible = true }.invoke(session)
            if (beforePause == null) controller.pause()
            controller.stop().destroy()
        }
    }

    @Test fun modalNeutralPulseCrossesTraversalBarrierOnlyWhileOpen() =
        withDrivingSession { activity, link, _, _ ->
            val looper = android.os.Looper.getMainLooper()
            val main = org.robolectric.Shadows.shadowOf(looper)
            val queue = looper.queue
            val post = queue.javaClass.getDeclaredMethod("postSyncBarrier").apply { isAccessible = true }
            val remove = queue.javaClass.getDeclaredMethod("removeSyncBarrier", Integer.TYPE).apply { isAccessible = true }
            val cadence = activity.javaClass.getDeclaredField("inputCadence").apply { isAccessible = true }
                .get(activity) as InputPublicationCadence
            cadence.useRate(UdpRate.EXPERIMENT_120)
            val root = activity.findViewById<ViewGroup>(android.R.id.content)
            root.named("Control Center").performClick()
            val panel = root.descendants.filterIsInstance<ControlCenterPanel>().single()
            val start = link.snapshot
            val token = post.invoke(queue)
            try {
                main.idleFor(7, java.util.concurrent.TimeUnit.MILLISECONDS)
                assertSame(start, link.snapshot)
                main.idleFor(1, java.util.concurrent.TimeUnit.MILLISECONDS)
                assertTrue("neutral publication blocked by traversal", link.snapshot !== start)
                assertEquals(Controls.NEUTRAL, link.snapshot.controls)
                assertSame(start.movementAuthority, link.snapshot.movementAuthority)
                val last = link.snapshot
                panel.dismiss()
                main.idleFor(9, java.util.concurrent.TimeUnit.MILLISECONDS)
                assertSame("async pulse escaped the modal", last, link.snapshot)
            } finally {
                remove.invoke(queue, token)
            }
            val beforeIdle = link.snapshot
            main.idle()
            assertNotSame(beforeIdle, link.snapshot)
        }

    @Test fun racingOwnerNegotiatesAndWithdrawsForSettings() =
        withDrivingSession { activity, link, engine, state ->
            val root = activity.findViewById<ViewGroup>(android.R.id.content)
            val pad = root.descendants.filterIsInstance<ControllerView>().single()
            val refresh = activity.javaClass.getDeclaredMethod("refreshReadout").apply { isAccessible = true }
            refresh.invoke(activity)
            assertNull(pad.handbrake)
            assertNull(link.digitalOwner(activity))
            val session = link.javaClass.getDeclaredField("current").apply { isAccessible = true }.get(link)
            session.javaClass.getDeclaredField("digitalProtocol").apply { isAccessible = true }.setBoolean(session, true)
            refresh.invoke(activity)
            assertSame(state, link.digitalOwner(activity))
            pad.layoutAt(1200, 500)
            org.robolectric.shadows.ShadowSystemClock.advanceBy(java.time.Duration.ofMillis(4))
            val now = SystemClock.elapsedRealtimeNanos() / 1000
            link.publish(engine.inputForSession(link.view, now, now, 0, true)!!, activity)
            val at = SystemClock.uptimeMillis()
            val event = MotionEvent.obtain(at, at, MotionEvent.ACTION_DOWN, 120f, 460f, 0)
            try { pad.onTouchEvent(event) } finally { event.recycle() }
            val plan = state.plan(link.snapshot, now, now)!!
            assertTrue(plan.extended)
            assertEquals(XboxKey.A.bit, plan.digitalStorage.held)
            root.named("Control Center").performClick()
            assertFalse(pad.handbrake!!.held)
            assertFalse(state.sending(2, plan, now, now))
        }

    @Test fun connectedModalEntryRetiresPreparedMovementBeforeNeutralPublication() =
        withDrivingSession { activity, link, engine, state ->
            val root = activity.findViewById<ViewGroup>(android.R.id.content)
            var seq = 1L
            for (truck in listOf(false,true)) for (settings in listOf(false,true)) {
                org.robolectric.shadows.ShadowSystemClock.advanceBy(java.time.Duration.ofMillis(2))
                val at = SystemClock.elapsedRealtimeNanos()/1000
                assertTrue(engine.down(1,Role.STEER,0f,0f))
                assertTrue(engine.down(2,Role.PEDALS,400f,200f))
                engine.move(1,40f,0f)
                engine.move(2,400f,80f)
                val old = engine.inputForSession(link.view,at-2,at-2,0,true)!!
                link.publish(old)
                if (truck) {
                    state.useDigital(true,at-3)
                    state.publishDigital(old)
                    assertNotEquals(0L,state.digitalDown(XboxKey.LB,DigitalGesture.HOLD,at-1,at-1))
                }
                val p = state.plan(link.snapshot,at,at)!!
                assertTrue(p.armed && old.controls.throttle>0 && old.controls.steering>0)
                assertEquals(truck,p.extended)
                val key = ByteArray(32)
                val encoder = LanWire.InputEncoder(LanWire.PacketMac(key),true,
                    if (p.extended) p.digitalStorage else null)
                encoder.encode(1,seq+1,p.epoch,old,at,p.armed,false,false,p.buttonInteractive,0,false)
                assertTrue(LanWire.authentic(encoder.bytes,encoder.bytes.size-16,key))
                if (settings) root.named("Control Center").performClick() else activity.reconnectSavedPc()
                assertFalse(state.sending(++seq,p,at))
                assertFalse(p.reencode)
                val neutral = link.snapshot
                assertNotSame(old.movementAuthority,neutral.movementAuthority)
                assertEquals(Controls.NEUTRAL,neutral.controls)
                assertTrue(engine.contacts.isEmpty() && neutral.producedUs >= at)
                // A selection spanning modal retirement can skip a slot before encoding.
                assertNull(state.planInto(SendPlan(0, false, false), old, neutral.producedUs, at) { link.snapshot })
                val next = state.plan(neutral,neutral.producedUs,at)!!
                assertTrue(next.armed && !next.extended && state.sending(++seq,next,neutral.producedUs))
                if (settings) {
                    activity.reconnectSavedPc()
                    assertNotSame(neutral.movementAuthority,link.snapshot.movementAuthority)
                }
                root.descendants.filterIsInstance<ConnectionHub>().single().dismiss()
            }
        }

    @Test fun surfaceLossWithdrawsBeforeRendererQuitEvenWhenSenderAndRendererStall() {
        for (truck in listOf(false,true)) withDrivingSession { activity, link, engine, state ->
            val pad = activity.findViewById<ViewGroup>(android.R.id.content)
                .descendants.filterIsInstance<ControllerView>().single()
            val at = SystemClock.elapsedRealtimeNanos()/1000
            assertTrue(engine.down(1,Role.STEER,0f,0f))
            assertTrue(engine.down(2,Role.PEDALS,400f,200f))
            engine.move(1,40f,0f)
            engine.move(2,if (truck) 400f else 280f,80f)
            val old = engine.inputForSession(link.view,at-2,at-2,0,true)!!
            assertTrue(old.controls.steering > 0 && (if (truck) old.controls.throttle else old.controls.brake) > 0)
            link.publish(old)
            if (truck) {
                state.useDigital(true,at-3)
                state.publishDigital(old)
                for (key in listOf(XboxKey.LB,XboxKey.RB))
                    assertNotEquals(0L,state.digitalDown(key,DigitalGesture.HOLD,at-1,at-1))
            }
            val plan = state.plan(old,at,at)!!
            assertEquals(truck,plan.extended)
            if (truck) assertEquals(768,plan.digitalStorage.held)
            val encoder = LanWire.InputEncoder(LanWire.PacketMac(ByteArray(32)),true,
                if (truck) plan.digitalStorage else null)
            encoder.encode(1,2,plan.epoch,old,at,true,false,false,true,0,false)
            val release = java.util.concurrent.CountDownLatch(1)
            val worker = object : android.os.HandlerThread("blocked") {
                override fun run() { release.await() }
                override fun quitSafely(): Boolean {
                    assertTrue(isAlive && engine.contacts.isEmpty())
                    assertEquals("stop",state.command().name)
                    assertTrue(link.view.connected && !link.snapshot.enabled && link.snapshot.producedUs >= at)
                    assertEquals(Controls.NEUTRAL,link.snapshot.controls)
                    assertNotSame(old.movementAuthority,link.snapshot.movementAuthority)
                    assertFalse(state.sending(2,plan,at,at+51000))
                    assertFalse(plan.reencode)
                    if (truck) Thread.currentThread().interrupt()
                    return true
                }
            }
            pad.javaClass.getDeclaredField("renderThread").apply { isAccessible=true }.set(pad,worker)
            worker.start()
            try {
                pad.surfaceDestroyed(pad.holder)
                assertEquals(truck, Thread.interrupted())
                assertTrue(worker.isAlive)
                val stop = state.command()
                activity.onWindowFocusChanged(false)
                pad.surfaceDestroyed(pad.holder)
                assertEquals(stop,state.command())
                assertFalse(state.sending(2,plan,at,at+52000))
            } finally { Thread.interrupted(); release.countDown(); worker.join() }
        }
    }

    @Test fun focusBeforeSurfaceDoesNotRepeatStop() =
        withDrivingSession { activity, link, engine, state ->
            val pad = activity.findViewById<ViewGroup>(android.R.id.content)
                .descendants.filterIsInstance<ControllerView>().single()
            engine.down(1,Role.STEER,0f,0f)
            activity.onWindowFocusChanged(false)
            val stop = state.command()
            assertEquals("stop",stop.name)
            pad.surfaceDestroyed(pad.holder)
            assertTrue(engine.contacts.isEmpty() && link.view.connected)
            assertEquals(stop,state.command())
        }

    @Test fun pauseBeforeSurfaceRetiresPreparedHornAndGyroContactsOnce() {
        val at = SystemClock.elapsedRealtimeNanos()/1000
        lateinit var plan: SendPlan
        withDrivingSession(beforePause = { engine,state ->
            engine.setMode(DrivingMode.GYRO)
            engine.gyroReady = true
            engine.gyroSteering = .5f
            assertTrue(engine.down(1,Role.THROTTLE,400f,200f))
            engine.move(1,400f,100f)
            val input = engine.inputForSession(state.view,at,0,at,true)!!
            assertTrue(input.controls.throttle>0 && input.controls.steering>0)
            state.useDigital(true,at-1)
            state.publishDigital(input)
            assertNotEquals(0L,state.digitalDown(XboxKey.LB,DigitalGesture.HOLD,at+1,at+1))
            plan = state.plan(input,at+2,at+2)!!
            assertTrue(plan.extended && plan.armed)
        }) { activity,link,engine,state ->
            val stop = state.command()
            assertEquals("stop",stop.name)
            val pad = activity.findViewById<ViewGroup>(android.R.id.content)
                .descendants.filterIsInstance<ControllerView>().single()
            pad.surfaceDestroyed(pad.holder)
            assertEquals(stop,state.command())
            assertTrue(link.view.connected && !engine.hasContacts && !engine.gyroReady)
            assertEquals(Controls.NEUTRAL,engine.output())
            assertFalse(state.sending(2,plan,at+2))
        }
    }

    @Test fun delayedPlanCannotAffectFreshHornAfterSurfaceOrSettingsRestoration() {
        for (surface in listOf(true,false)) withDrivingSession { activity,link,engine,state ->
            val root = activity.findViewById<ViewGroup>(android.R.id.content)
            val pad = root.descendants.filterIsInstance<ControllerView>().single()
            fun now() = SystemClock.elapsedRealtimeNanos()/1000
            fun advance(ms: Long) = org.robolectric.shadows.ShadowSystemClock.advanceBy(java.time.Duration.ofMillis(ms))
            val first = now()
            // Keep the simulated peer consistent with the coordinator when the Activity
            // checks negotiated capabilities again after the modal or surface transition.
            val peer = link.javaClass.getDeclaredField("current").apply { isAccessible = true }.get(link)
            peer.javaClass.getDeclaredField("digitalProtocol").apply { isAccessible = true }.setBoolean(peer, true)
            state.useDigital(true,first-4)
            engine.down(1,Role.STEER,0f,0f)
            engine.move(1,50f,0f)
            val old = engine.inputForSession(state.view,first-2,first-2,0,true)!!
            state.publishDigital(old)
            val ticket = state.digitalDown(XboxKey.LB,DigitalGesture.HOLD,first-1,first-1)
            val prepared = state.plan(old,first,first)!!
            assertEquals(256,prepared.digitalStorage.held)
            if (surface) pad.surfaceDestroyed(pad.holder)
            else root.named("Control Center").performClick()
            advance(60)
            if (surface) {
                assertEquals("stop",state.command().name)
                state.ack(ControlAck(false,true,true,3,2,"Ready",true),now())
                pad.surfaceCreated(pad.holder)
                link.setInteractive(activity,true) // Simulate restored focus in the detached window.
                advance(2)
                fun publish() = engine.inputForSession(link.view,now(),now(),0,true)!!
                val proof = state.plan(publish(),now(),now())!!
                assertTrue(!proof.armed && state.sending(3,proof,now()))
                state.feedback(3,0,now())
                advance(2)
                state.plan(publish(),now(),now())
                assertEquals(LinkCommand(3,"arm"),state.command())
                state.ack(ControlAck(true,true,true,4,3,"Driving",true),now())
            } else root.descendants.filterIsInstance<ControlCenterPanel>().single().dismiss()
            advance(2)
            val fresh = engine.inputForSession(link.view,now(),now(),0,true)!!
            assertEquals(Controls.NEUTRAL,fresh.controls)
            state.publishDigital(fresh)
            advance(1)
            val replacement = state.digitalDown(XboxKey.LB,DigitalGesture.HOLD,now(),now())
            assertTrue(replacement != 0L && replacement != ticket)
            state.digitalFinish(XboxKey.LB,ticket,now(),now(),true)
            assertFalse(state.sending(2,prepared,first))
            assertFalse(prepared.reencode)
            val next = state.plan(fresh,now(),now())!!
            assertTrue(next.armed && next.extended && next.digitalStorage.held == 256)
            assertTrue(state.sending(4,next,now()))
            if (surface) pad.surfaceDestroyed(pad.holder)
        }
    }

    @Test fun horizontalCenterPreservesSectionGeometry() {
        val controller = Robolectric.buildActivity(MainActivity::class.java).create()
        try {
            val host = controller.get().findViewById<ViewGroup>(android.R.id.content).getChildAt(0) as ViewGroup
            host.layoutDirection = View.LAYOUT_DIRECTION_LTR
            host.layoutAt(1728, 780)
            host.named("Control Center").performClick()
            fun drain() = org.robolectric.Shadows.shadowOf(android.os.Looper.getMainLooper()).idle()
            drain()
            val panel = host.descendants.filterIsInstance<ControlCenterPanel>().single()
            val workspace = panel.getChildAt(0) as ViewGroup
            val rail = workspace.getChildAt(0) as ViewGroup
            val detail = workspace.getChildAt(1) as ViewGroup

            // Include scroll viewports, padding and every descendant in section-local coordinates.
            fun geometry(section: ViewGroup) = (sequenceOf(section) + section.descendants).map {
                listOf(it.javaClass.simpleName, it.visibility, if (it === section) 0 else it.left,
                    it.top, it.width, it.height, it.paddingLeft, it.paddingTop, it.paddingRight,
                    it.paddingBottom, it.scrollX, it.scrollY)
            }.toList()

            host.layoutAt(1728, 780)
            val log = System.getenv("DRIVEBENCH_GEOMETRY_LOG")?.let { File(it) }
            val measurements = StringBuilder()
            for (name in listOf("Steering", "Cockpit", "Pedals", "Connection", "Advanced & Diagnostics", "Help & About")) {
                panel.named(name).performClick()
                drain()
                for ((w, h) in listOf(1040 to 600, 1200 to 680, 1728 to 780, 2240 to 640)) {
                    val inset = if (w == 2240) 48 else 0
                    panel.setPadding(inset, inset / 2, inset / 2, inset / 4)
                    host.layoutAt(w, h)
                    assertTrue(panel.named(name).isSelected)
                    val x = workspace.left + rail.left
                    val rightX = workspace.left + detail.left
                    val leftGeometry = geometry(rail)
                    val rightGeometry = geometry(detail)
                    if (log != null) measurements.appendLine("$name $w $x $rightX ${workspace.top} $leftGeometry $rightGeometry")
                    assertEquals(inset / 2, workspace.top)
                    assertEquals(h, workspace.bottom)
                    assertEquals(inset + if (w > 1200) 60 else 0, x)
                    assertEquals(w - inset / 2, rightX + detail.width)
                    if (w <= 1200) {
                        assertNotNull(workspace.background)
                        continue
                    }
                    assertNull(workspace.background)
                    assertEquals(368, rail.width)
                    assertEquals(856, detail.width)
                    assertEquals(h, workspace.top + detail.bottom)
                    assertEquals(h, workspace.top + rail.bottom)
                    assertEquals(h - inset / 4, workspace.top + detail.getChildAt(1).bottom)
                    assertEquals(h - inset / 4, workspace.top + rail.getChildAt(0).bottom)
                    val header = detail.getChildAt(0) as ViewGroup
                    val heading = header.getChildAt(0) as android.widget.TextView
                    assertEquals(name, heading.text.toString())
                    assertNotNull(heading.compoundDrawablesRelative[0])
                    val navTitle = rail.descendants.filterIsInstance<android.widget.TextView>()
                        .single { it.text == "Navigation" }
                    assertTrue(navTitle.isAccessibilityHeading)
                    assertEquals(View.VISIBLE, navTitle.visibility)
                    assertEquals(android.view.Gravity.CENTER, navTitle.gravity)
                    assertEquals(1, navTitle.lineCount)
                    if (w == 1728) capture(host, "nav-" + name.substringBefore(" "))
                    assertEquals(detail.width.toFloat(), (heading.left + heading.right).toFloat(), 1f)
                    assertEquals(detail.width - 16, header.getChildAt(1).right)
                    assertTrue(heading.right < header.getChildAt(1).left)
                    assertEquals(1, heading.lineCount)
                    val labels = rail.descendants.filterIsInstance<Button>().toList()
                    assertEquals(6, labels.size)
                    labels.forEachIndexed { index, label ->
                        assertTrue(label.typeface.isBold)
                        assertEquals(96, label.height)
                        assertEquals(index * 96, label.top)
                        assertEquals(1, label.lineCount)
                        assertEquals(0, label.layout.getEllipsisCount(0))
                    }
                    assertTrue(x + rail.width < rightX)
                    assertNotNull(rail.background)
                    assertNotNull(detail.background)

                    val pageGeometry = geometry(detail.getChildAt(1) as ViewGroup)
                    // Recreate the joined 600 dp workspace at the same right edge and height.
                    panel.setPadding(w - inset / 2 - 1200, inset / 2, inset / 2, inset / 4)
                    host.layoutAt(w, h)
                    assertNotNull(workspace.background)
                    assertEquals(workspace.left + detail.left, rightX)
                    assertEquals(344, rail.width)
                    assertEquals(856, detail.width)
                    // The existing scrollable settings page must retain every internal measurement.
                    assertEquals(pageGeometry, geometry(detail.getChildAt(1) as ViewGroup))
                }
            }
            log?.writeText(measurements.toString())
            panel.goBack()
            assertNull(panel.parent)
        } finally {
            controller.destroy()
        }
    }

    @Test fun helpAndVibrationSettings() {
        val controller = Robolectric.buildActivity(MainActivity::class.java).create()
        try {
            val activity = controller.get()
            val host = activity.findViewById<ViewGroup>(android.R.id.content).getChildAt(0) as ViewGroup
            host.layoutDirection = View.LAYOUT_DIRECTION_LTR
            host.layoutAt(1040, 480)
            val pad = host.descendants.filterIsInstance<ControllerView>().single()
            // Use an unstarted worker to exercise the card without a motor or background thread.
            val worker = AndroidNeutralHaptics(activity)
            ControllerView::class.java.getDeclaredField("neutralHaptics").apply {
                isAccessible = true
                set(pad, worker)
            }
            fun click(name: String) {
                host.named(name).performClick()
                org.robolectric.Shadows.shadowOf(android.os.Looper.getMainLooper()).idle()
                host.layoutAt(1040, 480)
            }
            fun text(id: Int) = host.descendants.filterIsInstance<android.widget.TextView>()
                .single { it.text.toString() == activity.getString(id) }
            for (hardware in listOf(HapticCapabilities(true, true, true),
                HapticCapabilities(true, true, false), HapticCapabilities(true, false))) {
                AndroidNeutralHaptics::class.java.getDeclaredField("capabilities").apply {
                    isAccessible = true
                    set(worker, hardware)
                }
                click("Control Center")
                val strip = host.descendants.filterIsInstance<android.widget.HorizontalScrollView>()
                    .first { it.visibility == View.VISIBLE }
                strip.scrollTo(strip.getChildAt(0).width, 0)
                val last = host.named("Help & About")
                assertTrue(last.width >= 96 && last.height >= 96)
                assertTrue(last.right <= strip.scrollX + strip.width)
                click("Pedals")
                assertFalse(host.descendants.any { it is PedalGestureDiagram })
                assertEquals(hardware.amplitudeControl, text(R.string.haptic_intensity).visibility == View.VISIBLE)
                assertEquals(hardware.amplitudeControl, text(R.string.haptic_light).parent.let { (it as View).visibility == View.VISIBLE })
                val test = text(R.string.test_pedal_vibration)
                assertEquals(hardware.available, test.visibility == View.VISIBLE)
                if (hardware.available) {
                    val toggle = text(R.string.pedal_vibration_description) as android.widget.Switch
                    assertTrue(test.isEnabled)
                    toggle.performClick()
                    assertFalse(test.isEnabled)
                    toggle.performClick()
                    assertTrue(test.isEnabled)
                    val duration = host.named(activity.getString(R.string.haptic_duration_accessibility)) as android.widget.SeekBar
                    assertEquals(4, duration.max)
                    assertEquals(1, duration.progress)
                } else assertEquals(View.VISIBLE, text(R.string.haptic_unavailable).visibility)
                assertFalse(host.descendants.filterIsInstance<android.widget.TextView>().any { "queued=" in it.text })
                if (hardware.amplitudeControl) {
                    click("Advanced & Diagnostics")
                    assertEquals("Control update rate", text(R.string.udp_rate_title).text.toString())
                    assertFalse(host.descendants.filterIsInstance<android.widget.TextView>().any {
                        it.text == activity.getString(R.string.control_center_about)
                    })
                    click("Help & About")
                    val diagram = host.descendants.filterIsInstance<PedalGestureDiagram>().single()
                    assertEquals(ThrottleDirection.UP, diagram.direction)
                    text(R.string.control_center_about)
                    text(R.string.control_center_pedal_up_help)
                    click("Pedals")
                    text(R.string.throttle_direction_down).performClick()
                    click("Help & About")
                    assertEquals(ThrottleDirection.DOWN, diagram.direction)
                    text(R.string.control_center_pedal_down_help)
                }
                click("Close")
            }
        } finally {
            controller.destroy()
        }
    }

    @Test fun refreshKeepsBothLabelsStableUntilResultsSettle() {
        val controller = Robolectric.buildActivity(android.app.Activity::class.java).setup()
        val activity = controller.get()
        val link = PhoneLink(activity)
        val pin = "a".repeat(64)
        val pc = TrustedPc(pin, "c".repeat(43), "d".repeat(43), PcEndpoint("192.168.2.2", 5000))
        val hub = ConnectionHub(activity, link, { _, _, _ -> fail() }, {}, {})
        try {
            activity.setContentView(hub)
            PhoneLink::class.java.getDeclaredField("remembered").apply { isAccessible = true }.set(link, listOf(pc))
            val network = org.robolectric.shadows.ShadowNetwork.newInstance(42)
            val found = ConnectionHub::class.java.getDeclaredField("found").apply { isAccessible = true }
            fun rediscover() {
                found.set(hub, listOf(DiscoveredPc(pin, "Desk", "192.168.2.2", 5000, true, network)))
                hub.update(link.view)
            }
            fun text() = hub.descendants.filterIsInstance<android.widget.TextView>().joinToString { it.text }
            val main = org.robolectric.Shadows.shadowOf(android.os.Looper.getMainLooper())
            rediscover()
            val before = text()
            assertTrue(before.contains("Available") && before.contains("Tap a computer"))
            hub.named("Refresh").performClick()
            assertTrue((found.get(hub) as List<*>).isEmpty())
            assertEquals(before, text())
            rediscover()
            main.idleFor(400, java.util.concurrent.TimeUnit.MILLISECONDS)
            assertEquals(before, text())
            hub.named("Refresh").performClick()
            main.idleFor(200, java.util.concurrent.TimeUnit.MILLISECONDS)
            hub.named("Refresh").performClick()
            main.idleFor(200, java.util.concurrent.TimeUnit.MILLISECONDS)
            assertTrue(text().contains("Saved · Not found"))
            assertFalse(text().contains("Tap a computer"))
        } finally {
            hub.dismiss()
            controller.destroy()
        }
    }

    @Test fun connectionOverviewUsesHubAndGyroHelpFollowsMode() {
        val controller = Robolectric.buildActivity(MainActivity::class.java).create().start().resume()
        try {
            val host = controller.get().findViewById<ViewGroup>(android.R.id.content).getChildAt(0) as ViewGroup
            fun settle() {
                org.robolectric.Shadows.shadowOf(android.os.Looper.getMainLooper()).idle()
                host.layoutAt(1600, 650)
            }
            fun click(name: String) { host.named(name).performClick(); settle() }
            settle()
            click("Control Center")
            host.descendants.filterIsInstance<android.widget.RadioButton>().single { it.text == "Gyro steering" }.performClick()
            click("Pedals")
            click("Help & About")
            val diagram = host.descendants.filterIsInstance<PedalGestureDiagram>().single()
            fun group(v: View) = generateSequence(v) { it.parent as? View }.filterIsInstance<ControlCenterGroup>().first()
            assertEquals(View.GONE, group(diagram).visibility)
            val test = host.descendants.filterIsInstance<Button>().single { it.text == "Test vibration" }
            assertEquals(View.GONE, group(test).visibility)
            click("Steering")
            host.descendants.filterIsInstance<android.widget.RadioButton>().single { it.text == "Touch steering" }.performClick()
            assertEquals(View.VISIBLE, group(diagram).visibility)
            assertEquals(View.VISIBLE, group(test).visibility)
            click("Connection")
            val buttons = host.descendants.filterIsInstance<Button>().toList()
            assertFalse(buttons.any { "Forget" in it.text || "Reconnect" in it.text })
            buttons.single { it.text == "Open Connection Hub" }.performClick()
            settle()
            assertTrue(host.descendants.any { it is ConnectionHub })
            assertFalse(host.descendants.any { it is ControlCenterPanel })
        } finally { controller.pause().stop().destroy() }
    }

    @Test fun recorderActionsStayInlineAndIndicateReadiness() {
        org.junit.Assume.assumeTrue(BuildConfig.DB11)
        RuntimeEnvironment.setFontScale(1.3f)
        val controller = Robolectric.buildActivity(MainActivity::class.java).create()
        try {
            val host = controller.get().findViewById<ViewGroup>(android.R.id.content).getChildAt(0) as ViewGroup
            host.layoutAt(1600, 600)
            val main = org.robolectric.Shadows.shadowOf(android.os.Looper.getMainLooper())
            host.named("Control Center").performClick()
            main.idle()
            host.layoutAt(1600, 600)
            host.named("Advanced & Diagnostics").performClick()
            main.idle()
            host.layoutAt(1600, 600)
            val toggle = host.named("Start latency recording") as Button
            val export = host.named("Export latency CSV") as Button
            fun verifyRow() {
                host.layoutAt(1600, 600)
                assertSame(toggle.parent, export.parent)
                assertTrue(toggle.right < export.left)
                assertEquals(toggle.top, export.top)
                assertEquals(1, export.lineCount)
            }
            verifyRow()
            assertFalse(export.isEnabled)
            toggle.performClick()
            verifyRow()
            assertEquals("Stop", toggle.text.toString())
            assertFalse(export.isEnabled)
            toggle.performClick()
            verifyRow()
            assertEquals("Start", toggle.text.toString())
            assertEquals("✓ Export", export.text.toString())
            assertTrue(export.isEnabled)
        } finally {
            LatencyCapture.active = null
            LatencyCapture.saved = null
            controller.destroy()
        }
    }

    @Test fun horizontalCenterLargeLabelsAndBottomBar() {
        RuntimeEnvironment.setFontScale(1.3f)
        val controller = Robolectric.buildActivity(MainActivity::class.java).create()
        try {
            val host = controller.get().findViewById<ViewGroup>(android.R.id.content).getChildAt(0) as ViewGroup
            host.layoutDirection = View.LAYOUT_DIRECTION_LTR
            host.layoutAt(1600, 600)
            host.named("Control Center").performClick()
            val main = org.robolectric.Shadows.shadowOf(android.os.Looper.getMainLooper())
            main.idle()
            val panel = host.descendants.filterIsInstance<ControlCenterPanel>().single()
            panel.setPadding(0, 0, 0, 96)
            host.layoutAt(1600, 600)
            panel.named("Advanced & Diagnostics").performClick()
            main.idle()
            host.layoutAt(1600, 600)
            val workspace = panel.getChildAt(0) as ViewGroup
            val rail = workspace.getChildAt(0) as ViewGroup
            val detail = workspace.getChildAt(1) as ViewGroup
            val header = detail.getChildAt(0) as ViewGroup
            val heading = header.getChildAt(0) as android.widget.TextView
            assertEquals(detail.width.toFloat(), (heading.left + heading.right).toFloat(), 1f)
            assertEquals(1, heading.lineCount)
            assertTrue(heading.right < header.getChildAt(1).left)
            for (label in rail.descendants.filterIsInstance<Button>() + heading) {
                assertTrue(label.layout.height <= label.height - label.compoundPaddingTop - label.compoundPaddingBottom)
                for (line in 0 until label.lineCount) assertEquals(0, label.layout.getEllipsisCount(line))
            }
            assertEquals(600, rail.bottom)
            assertEquals(600, detail.bottom)
            for (scroll in listOf(rail.getChildAt(0) as android.widget.ScrollView,
                detail.descendants.filterIsInstance<android.widget.ScrollView>().first { it.visibility == View.VISIBLE })) {
                val content = scroll.getChildAt(0)
                scroll.scrollTo(0, content.height)
                assertTrue(content.bottom - scroll.scrollY <= scroll.height)
                assertTrue(scroll.bottom <= 504)
            }
            panel.goBack()
        } finally {
            controller.destroy()
        }
    }

    @Test fun cockpitAndProfileCards() {
        // Supply the hardware capability so gyro guidance and recenter are rendered.
        val manager = RuntimeEnvironment.getApplication().getSystemService(android.hardware.SensorManager::class.java)
        org.robolectric.Shadows.shadowOf(manager).addSensor(org.robolectric.shadows.ShadowSensor.newInstance(
            android.hardware.Sensor.TYPE_GAME_ROTATION_VECTOR))
        val controller = Robolectric.buildActivity(MainActivity::class.java).create()
        val activity = controller.get()
        val prefs = activity.getSharedPreferences("controls", Context.MODE_PRIVATE)
        val host = activity.findViewById<ViewGroup>(android.R.id.content).getChildAt(0) as ViewGroup
        // A detached hierarchy has no decor parent to resolve relative drawable positions.
        host.layoutDirection = View.LAYOUT_DIRECTION_LTR
        fun layout() = host.layoutAt(1728, 780)
        layout()
        val pad = host.descendants.filterIsInstance<ControllerView>().single()
        val connect = host.descendants.filterIsInstance<Button>().first { it.text.toString() == "Connect" }
        assertNotNull(connect.compoundDrawables[0])
        assertEquals(DrivingProfile.STANDARD, DrivingProfile.load(prefs))
        assertEquals(Rect(12, 100, 1716, 780), pad.bounds())
        val offline = host.descendants.filterIsInstance<android.widget.TextView>().first { it.text == "Offline" }
        assertNotNull(offline.compoundDrawablesRelative[0])
        capture(host, "standard")
        if (System.getenv("DRIVEBENCH_PROFILE_SHOTS") != null) {
            val engine = activity.javaClass.getDeclaredField("engine").apply { isAccessible = true }.get(activity) as ControlEngine
            engine.setMode(DrivingMode.GYRO)
            pad.handbrake!!.update(true, true)
            val at = SystemClock.uptimeMillis()
            val event = MotionEvent.obtain(at, at, MotionEvent.ACTION_DOWN, 1500f, 650f, 0)
            try { pad.onTouchEvent(event) } finally { event.recycle() }
            assertTrue(pad.handbrake!!.held)
            capture(host, "racing-gyro")
            pad.handbrake!!.cancel()
            engine.setMode(DrivingMode.TOUCH)
        }
        capture(host, "throttle", Controls(throttle = .65f))
        capture(host, "brake", Controls(brake = .55f))
        if (System.getenv("DRIVEBENCH_PROFILE_SHOTS") != null) {
            connect.performClick()
            layout()
            capture(host, "hub")
            host.named("Pair new PC").performClick()
            layout()
            capture(host, "pairing")
            host.descendants.filterIsInstance<ConnectionHub>().single().dismiss()
        }
        host.named("Control Center").performClick()
        org.robolectric.Shadows.shadowOf(android.os.Looper.getMainLooper()).idle()
        layout()
        val panel = host.descendants.filterIsInstance<ControlCenterPanel>().single()
        if (System.getenv("DRIVEBENCH_PROFILE_SHOTS") != null) {
            for (name in listOf("Steering", "Pedals", "Connection", "Advanced & Diagnostics", "Help & About")) {
                panel.named(name).performClick()
                org.robolectric.Shadows.shadowOf(android.os.Looper.getMainLooper()).idle()
                layout()
                capture(host, name.substringBefore(" ").lowercase())
                if (name == "Advanced & Diagnostics" || name == "Pedals") {
                    val scroll = panel.descendants.filterIsInstance<android.widget.ScrollView>()
                        .last { it.visibility == View.VISIBLE }
                    scroll.scrollTo(0, scroll.getChildAt(0).height)
                    capture(host, if (name == "Pedals") "haptics" else "rates")
                }
            }
        }
        val rail = panel.named("Steering").parent as ViewGroup
        val nav = (0 until rail.childCount).map { rail.getChildAt(it).contentDescription.toString() }
        assertEquals(listOf("Steering", "Cockpit", "Pedals", "Connection", "Advanced & Diagnostics", "Help & About"), nav)
        panel.named("Cockpit").performClick()
        org.robolectric.Shadows.shadowOf(android.os.Looper.getMainLooper()).idle()
        layout()
        if (System.getenv("DRIVEBENCH_PROFILE_SHOTS") != null) {
            val scroll = panel.descendants.filterIsInstance<android.widget.ScrollView>().last { it.visibility == View.VISIBLE }
            scroll.scrollTo(0, scroll.getChildAt(0).height)
            capture(host, "racing-settings")
            scroll.scrollTo(0, 0)
        }
        val show = panel.descendants.filterIsInstance<android.widget.Switch>().single { it.text == "Show handbrake" }
        val vibration = panel.descendants.filterIsInstance<android.widget.RadioButton>().single { it.text == "Single pulse" }
        val mapping = panel.descendants.filterIsInstance<android.widget.RadioButton>().single { it.text == "RB" }
        assertTrue(show.isChecked)
        assertTrue(vibration.isChecked)
        mapping.performClick()
        val modes = vibration.parent as android.widget.RadioGroup
        val details = modes.parent as ViewGroup
        val strength = details.getChildAt(details.childCount - 1) as android.widget.RadioGroup
        fun selected(index: Int) = strength.checkedRadioButtonId == strength.getChildAt(index).id
        assertTrue(selected(1))
        strength.getChildAt(2).performClick()
        modes.getChildAt(2).performClick()
        assertTrue(selected(1))
        strength.getChildAt(0).performClick()
        assertEquals(HandbrakeVibration.CONTINUOUS, HandbrakeSettings.load(prefs).vibration)
        modes.getChildAt(1).performClick()
        assertTrue(selected(2))
        modes.getChildAt(2).performClick()
        assertTrue(selected(0))
        modes.getChildAt(0).performClick()
        assertEquals(View.GONE, strength.visibility)
        show.performClick()
        layout()
        assertEquals(HandbrakeSettings(false, XboxKey.RB, HandbrakeVibration.OFF,
            HandbrakeStrength.STRONG, HandbrakeStrength.LIGHT), HandbrakeSettings.load(prefs))
        assertEquals(View.GONE, (modes.parent as View).visibility)
        assertNull(pad.handbrake)
        assertEquals(Rect(12, 100, 1716, 736), pad.bounds())
        show.performClick()
        layout()
        assertEquals(HandbrakeSettings(true, XboxKey.RB, HandbrakeVibration.OFF,
            HandbrakeStrength.STRONG, HandbrakeStrength.LIGHT), pad.handbrake?.settings)
        val truck = panel.descendants.first { it.contentDescription?.startsWith("Simulation.") == true }
        assertTrue(panel.descendants.first { it.contentDescription?.startsWith("Racing.") == true }.isSelected)
        truck.performClick()
        layout()
        assertTrue(truck.isSelected)
        assertEquals(DrivingProfile.TRUCK, DrivingProfile.load(prefs))
        assertEquals("truck", prefs.getString("driving_profile", null))
        capture(host, "profiles")
        panel.dismiss()
        layout()
        val strip = host.descendants.filterIsInstance<TruckStrip>().single()
        strip.update(LinkView(), false, true)
        assertEquals(124, strip.height)
        val original = pad.bounds()
        assertEquals(Rect(12, 100, 1716, 648), original)
        capture(host, "primary")
        strip.named("More Simulation controls").performClick()
        layout()
        assertEquals(original, pad.bounds())
        capture(host, "secondary")
        strip.named("Back to primary controls").performClick()
        layout()
        assertEquals(original, pad.bounds())
        activity.javaClass.getDeclaredMethod("changeMode", DrivingMode::class.java)
            .apply { isAccessible = true }.invoke(activity, DrivingMode.GYRO)
        strip.update(LinkView(), false, true)
        layout()
        assertEquals(original, pad.bounds())
        capture(host, "gyro")
        capture(host, "gyro-brake", Controls(steering = .4f, brake = .72f))
        assertEquals(DrivingProfile.TRUCK, DrivingProfile.load(prefs))
        controller.destroy()
    }

    @Test @Config(qualifiers = "w640dp-h300dp-land-mdpi")
    fun compactRestorationAndOlderReceiver() {
        val prefs = RuntimeEnvironment.getApplication().getSharedPreferences("controls", Context.MODE_PRIVATE)
        prefs.edit().putFloat("travel", 97f).apply()
        DrivingProfile.TRUCK.save(prefs)
        val controller = Robolectric.buildActivity(MainActivity::class.java).create()
        val host = controller.get().findViewById<ViewGroup>(android.R.id.content).getChildAt(0) as ViewGroup
        host.layoutAt(640, 300)
        val strip = host.descendants.filterIsInstance<TruckStrip>().single()
        assertEquals(54, strip.height)
        capture(host, "compact")
        strip.update(LinkView(), false, true)
        fun insets(bar: Int) {
            val value = androidx.core.view.WindowInsetsCompat.Builder()
                .setInsets(androidx.core.view.WindowInsetsCompat.Type.systemGestures(), androidx.core.graphics.Insets.of(12, 0, 14, 22))
                .setInsets(androidx.core.view.WindowInsetsCompat.Type.navigationBars(), androidx.core.graphics.Insets.of(0, 0, 0, bar))
                .build()
            androidx.core.view.ViewCompat.dispatchApplyWindowInsets(host, value)
            host.layoutAt(640, 300)
        }
        insets(0)
        assertEquals(Rect(18, 246, 620, 300), strip.bounds())
        assertEquals(243, host.descendants.filterIsInstance<ControllerView>().single().bottom)
        for (page in 0..1) {
            for (bar in listOf(0, 48, 0)) {
                insets(bar)
                val row = strip.getChildAt(page) as ViewGroup
                assertEquals(View.VISIBLE, row.visibility)
                assertEquals(54, row.height)
                assertEquals(300, strip.bottom)
                val bitmap = Bitmap.createBitmap(strip.width, strip.height, Bitmap.Config.ARGB_8888)
                for (pressed in listOf(false, true)) {
                    val key = row.getChildAt(0) as ViewGroup
                    key.isPressed = pressed
                    strip.draw(Canvas(bitmap))
                    assertEquals(if (pressed) 0xff3a5360.toInt() else if (page == 0) 0xff21323f.toInt()
                        else 0xff172632.toInt(), bitmap.getPixel(key.width / 2, strip.height - 1))
                    assertTrue(strip.top + key.getChildAt(1).bottom <= 300 - bar)
                    assertTrue(key.width >= 48 && 300 - bar - strip.top >= 48)
                }
                row.getChildAt(0).isPressed = false
            }
            strip.named(if (page == 0) "More Simulation controls" else "Back to primary controls").performClick()
        }
        if (System.getenv("DRIVEBENCH_PROFILE_SHOTS") != null) {
            host.named("Control Center").performClick()
            org.robolectric.Shadows.shadowOf(android.os.Looper.getMainLooper()).idle()
            host.layoutAt(520, 300)
            capture(host, "compact-settings")
            host.descendants.filterIsInstance<ControlCenterPanel>().single().dismiss()
        }
        strip.update(LinkView(connected = true), false, true)
        assertFalse(strip.named("Horn").isEnabled)
        assertEquals(View.VISIBLE, strip.getChildAt(2).visibility)
        strip.update(LinkView(), false, true)
        assertTrue(strip.named("Horn").isEnabled)
        assertEquals(97f, prefs.getFloat("travel", 0f))
        controller.destroy()
    }

    @Test @Config(qualifiers = "w700dp-h320dp-land-mdpi")
    fun navigationRetiresHornWithoutDroppingDrivingContacts() {
        val context = RuntimeEnvironment.getApplication()
        lateinit var state: SessionCoordinator
        fun now() = SystemClock.elapsedRealtimeNanos() / 1000
        val engine = ControlEngine()
        val pad = ControllerView(context, engine, { true }, onInputChanged = { engine.output() })
        val strip = TruckStrip(context, true,
            { key, gesture -> DigitalTouchTarget(key, gesture) { state } },
            { state.changeTruckPage(now()) })
        val root = LinearLayout(context).apply {
            orientation = LinearLayout.VERTICAL
            isMotionEventSplittingEnabled = true
            addView(pad, LinearLayout.LayoutParams(-1, 266))
            addView(strip, LinearLayout.LayoutParams(-1, 54))
        }
        // Attach to a window so Android posts and executes the navigation click on UP.
        val window = Robolectric.buildActivity(android.app.Activity::class.java).setup()
        window.get().setContentView(root)
        org.robolectric.Shadows.shadowOf(android.os.Looper.getMainLooper()).idle()
        root.layoutAt(700, 320)
        // Start the digital lease after window setup and its simulated clock advancement.
        val t = now()
        state = drivingDigital(t)
        strip.update(state.view, true, true)
        val start = SystemClock.uptimeMillis()
        val xs = floatArrayOf(100f, 550f, 150f, 650f)
        val ys = floatArrayOf(100f, 200f, 290f, 290f)
        fun send(action: Int, count: Int) {
            val properties = Array(count) { MotionEvent.PointerProperties().apply {
                id = it
                toolType = MotionEvent.TOOL_TYPE_FINGER
            } }
            val coords = Array(count) { MotionEvent.PointerCoords().apply {
                x = xs[it]
                y = ys[it]
            } }
            val event = MotionEvent.obtain(start, SystemClock.uptimeMillis(), action, count, properties, coords,
                0, 0, 1f, 1f, 0, 0, android.view.InputDevice.SOURCE_TOUCHSCREEN, 0)
            try { assertTrue(root.dispatchTouchEvent(event)) } finally { event.recycle() }
        }
        // Direct ViewGroup dispatch bypasses ViewRootImpl, so inspect and clear
        // Android 14's per-event request bit as the window would between events.
        val info = View::class.java.getDeclaredField("mAttachInfo").apply { isAccessible = true }.get(pad)!!
        val requested = info.javaClass.getDeclaredField("mUnbufferedDispatchRequested").apply { isAccessible = true }
        assertFalse(requested.getBoolean(info))
        send(MotionEvent.ACTION_DOWN, 1)
        assertTrue(requested.getBoolean(info))
        requested.setBoolean(info, false)
        send(MotionEvent.ACTION_POINTER_DOWN or (1 shl 8), 2)
        xs[0] = 200f
        ys[1] = 50f
        send(MotionEvent.ACTION_MOVE, 2)
        assertFalse(requested.getBoolean(info))
        val driving = engine.output()
        assertTrue(driving.steering > 0 && driving.throttle > 0)
        send(MotionEvent.ACTION_POINTER_DOWN or (2 shl 8), 3)
        val prepared = state.plan(state.drivingSample(t), t, t)!!
        assertEquals(XboxKey.LB.bit, prepared.digitalStorage.held)
        send(MotionEvent.ACTION_POINTER_DOWN or (3 shl 8), 4)
        send(MotionEvent.ACTION_POINTER_UP or (3 shl 8), 4)
        org.robolectric.Shadows.shadowOf(android.os.Looper.getMainLooper()).idle()
        assertEquals(View.VISIBLE, strip.getChildAt(1).visibility)
        xs[3] = 130f
        org.robolectric.shadows.ShadowSystemClock.advanceBy(java.time.Duration.ofMillis(5))
        send(MotionEvent.ACTION_POINTER_DOWN or (3 shl 8), 4)
        assertTrue((strip.getChildAt(1) as ViewGroup).getChildAt(1).isPressed)
        send(MotionEvent.ACTION_POINTER_UP or (3 shl 8), 4)
        send(MotionEvent.ACTION_POINTER_UP or (2 shl 8), 3)
        assertEquals(listOf(Role.STEER, Role.PEDALS), engine.contacts.map { it.role })
        assertEquals(driving, engine.output())
        assertFalse(state.sending(2, prepared, t, now()))
        assertTrue(!prepared.reencode && prepared.extended && prepared.armed)
        val after = state.plan(state.drivingSample(t), now(), now())!!
        assertTrue(after.extended && after.armed)
        assertEquals(t, after.digitalStorage.publishedUs)
        assertEquals(0, after.digitalStorage.held)
        assertEquals(listOf(XboxKey.X.ordinal), after.digitalStorage.tapsUs.indices.filter {
            after.digitalStorage.tapsUs[it] > 0
        })
        assertTrue(state.sending(3, after, now()))
        send(MotionEvent.ACTION_CANCEL, 2)
        window.pause().stop().destroy()
    }

    @Test fun firstNewPageContactUsesExistingOwnerAndStrictPageTime() {
        fun now() = SystemClock.elapsedRealtimeNanos() / 1000
        fun advance(ms: Long) = org.robolectric.shadows.ShadowSystemClock.advanceBy(java.time.Duration.ofMillis(ms))
        for (rate in UdpRate.entries) for (back in listOf(false, true)) {
            val cadence = InputPublicationCadence().apply { useRate(rate) }
            for (ms in listOf(-1L, 0L, 1L, 5L, 10L, 20L)) {
                val state = drivingDigital(now())
                val strip = TruckStrip(RuntimeEnvironment.getApplication(), true,
                    { key, gesture -> DigitalTouchTarget(key, gesture) { state } },
                    { state.changeTruckPage(now()) })
                strip.update(state.view, true, true)
                strip.layoutAt(700, 54)
                fun row(i: Int) = strip.getChildAt(i) as ViewGroup
                if (back) row(0).getChildAt(6).performClick()
                advance(3)
                val start = now()
                state.publishDigital(state.drivingSample(start))
                if (back) row(1).getChildAt(0).performClick() else row(0).getChildAt(6).performClick()
                val incoming = row(if (back) 0 else 1)
                assertEquals(View.VISIBLE, incoming.visibility)
                val button = incoming.getChildAt(1)
                val boundary = SystemClock.uptimeMillis()
                advance(maxOf(1, ms))
                if (ms >= cadence.intervalMs) state.publishDigital(state.drivingSample(start + cadence.intervalMs * 1000))
                fun event(action: Int, at: Long) {
                    val event = MotionEvent.obtain(at, at, action, 1f, 1f, 0)
                    try { assertTrue(button.dispatchTouchEvent(event)) } finally { event.recycle() }
                }
                event(MotionEvent.ACTION_DOWN, boundary + ms)
                event(MotionEvent.ACTION_UP, boundary - 1)
                event(MotionEvent.ACTION_CANCEL, boundary - 1)
                event(MotionEvent.ACTION_MOVE, SystemClock.uptimeMillis())
                assertEquals("rate=$rate back=$back ms=$ms", ms > 0, button.isPressed)
                if (!back) event(MotionEvent.ACTION_UP, SystemClock.uptimeMillis())
                val plan = state.plan(state.drivingSample(start), now(), now())!!
                assertTrue(plan.extended)
                assertEquals(if (ms > 0 && back) 256 else 0, plan.digitalStorage.held)
                assertEquals(ms > 0 && !back, plan.digitalStorage.tapsUs[XboxKey.X.ordinal] > 0)
                if (back) event(MotionEvent.ACTION_UP, SystemClock.uptimeMillis())
            }
        }
    }
}
