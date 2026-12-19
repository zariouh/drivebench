package com.drivebench.controller

import android.content.Context
import android.graphics.Bitmap
import android.graphics.Canvas
import android.view.View
import android.view.ViewGroup
import android.widget.RadioButton
import android.widget.Switch
import androidx.core.view.descendants
import org.robolectric.Robolectric
import org.robolectric.Shadows.shadowOf
import org.junit.Assert.*
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.RuntimeEnvironment
import org.robolectric.annotation.Config
import org.robolectric.annotation.GraphicsMode

@RunWith(RobolectricTestRunner::class)
@Config(sdk = [34], qualifiers = "w480dp-h240dp-land-mdpi")
@GraphicsMode(GraphicsMode.Mode.NATIVE)
class PedalDisplayTest {
    private val context get() = RuntimeEnvironment.getApplication()
    private val prefs get() = context.getSharedPreferences("pedal-test", Context.MODE_PRIVATE)

    @Test fun guidanceIsConsumedOnceAndSkippedForExistingInstalls() {
        val info = context.packageManager.getPackageInfo(context.packageName, 0)
        info.firstInstallTime = 100
        info.lastUpdateTime = 100
        shadowOf(context.packageManager).installPackage(info)
        assertTrue(PedalDisplay(prefs).beginLaunch(context))
        assertFalse(PedalDisplay(prefs).beginLaunch(context))
        info.lastUpdateTime = 200
        shadowOf(context.packageManager).installPackage(info)
        assertFalse(PedalDisplay(prefs).beginLaunch(context))
        assertFalse(PedalDisplay(context.getSharedPreferences("legacy", 0)).beginLaunch(context))
    }

    @Test fun pedalPageShowsOnlyTheCurrentModesFillSwitches() {
        val controller = Robolectric.buildActivity(MainActivity::class.java).create()
        val activity = controller.get()
        val host = activity.findViewById<ViewGroup>(android.R.id.content).getChildAt(0) as ViewGroup
        host.layoutDirection = View.LAYOUT_DIRECTION_LTR
        fun layout() {
            host.measure(View.MeasureSpec.makeMeasureSpec(480, View.MeasureSpec.EXACTLY),
                View.MeasureSpec.makeMeasureSpec(240, View.MeasureSpec.EXACTLY))
            host.layout(0, 0, 480, 240)
        }
        layout()
        fun click(name: String) {
            host.descendants.first { it.contentDescription == name }.performClick()
            shadowOf(android.os.Looper.getMainLooper()).idle()
            layout()
        }
        fun toggle(vararg expected: PedalFill) {
            click("Pedals")
            for (fill in PedalFill.entries) {
                val button = host.descendants.filterIsInstance<Switch>().single { it.text == activity.getString(fill.label) }
                var parent = button.parent
                var visible = true
                while (parent is ViewGroup && parent !is ControlCenterPanel) {
                    if (parent.visibility != android.view.View.VISIBLE) visible = false
                    parent = parent.parent
                }
                assertEquals(fill in expected, visible)
                if (visible) button.performClick()
            }
        }
        try {
            click("Control Center")
            toggle(PedalFill.TOUCH_THROTTLE, PedalFill.TOUCH_BRAKE)
            click("Controls")
            host.descendants.filterIsInstance<RadioButton>().first { it.text == "Gyro steering" }.performClick()
            toggle(PedalFill.GYRO_THROTTLE, PedalFill.GYRO_BRAKE)
            val saved = PedalDisplay(activity.getSharedPreferences("controls", 0))
            assertEquals(PedalFill.entries.toSet(), saved.inverted)
        } finally {
            controller.destroy()
            PhoneConnection.mode = DrivingMode.TOUCH
        }
    }

    private fun draw(pad: ControllerView, state: ControlRenderState): Bitmap {
        val image = Bitmap.createBitmap(480, 80, Bitmap.Config.ARGB_8888)
        ControllerView::class.java.getDeclaredMethod("drawPad", Canvas::class.java, ControlRenderState::class.java)
            .apply { isAccessible = true }.invoke(pad, Canvas(image), state.copy(width = 480, height = 80))
        return image
    }

    @Test fun compactLabelsRemainAndOnlyTouchHintsFollowThrottleDirection() {
        val engine = ControlEngine()
        val first = ControllerView(context, engine, { true }, showPedalHints = true)
        val later = ControllerView(context, engine, { true })
        for (mode in DrivingMode.entries) {
            val state = ControlRenderState(mode = mode)
            val down = state.copy(throttleDirection = ThrottleDirection.DOWN)
            val idle = draw(later, state)
            val guided = draw(first, state)
            // Compare the pedal interiors, excluding steering and the rounded outer edges.
            fun hints(image: Bitmap) = Bitmap.createBitmap(image, 254, 26, 216, 36)
            assertFalse(hints(idle).sameAs(hints(guided)))
            assertTrue(hints(idle).sameAs(hints(draw(later, down))))
            assertEquals(mode == DrivingMode.GYRO, hints(guided).sameAs(hints(draw(first, down))))
            if (mode == DrivingMode.GYRO) {
                assertFalse(Bitmap.createBitmap(idle, 10, 26, 216, 30)
                    .sameAs(Bitmap.createBitmap(guided, 10, 26, 216, 30)))
            }
            val brakeX = if (mode == DrivingMode.TOUCH) 258 else 14
            for (image in listOf(idle, guided)) {
                fun ink(x: Int, color: Int) = (x until x + 60).any { i ->
                    (10..23).any { y -> image.getPixel(i, y) == color }
                }
                assertTrue(ink(brakeX, Palette.brake))
                assertTrue(ink(406, Palette.throttle))
            }
        }
    }

    @Test fun allFillsReverseIndependentlyAndPersistWithoutChangingInput() {
        val engine = ControlEngine().apply {
            down(1, Role.PEDALS, 400f, 200f)
            move(1, 400f, 140f)
        }
        val before = engine.output()
        assertTrue(before.throttle > 0f)
        val display = PedalDisplay(prefs)
        val pad = ControllerView(context, engine, { true }, pedalDisplay = display)
        fun check(fill: PedalFill, reversed: Boolean) {
            val gyro = fill == PedalFill.GYRO_BRAKE || fill == PedalFill.GYRO_THROTTLE
            val brake = fill == PedalFill.GYRO_BRAKE || fill == PedalFill.TOUCH_BRAKE
            val image = draw(pad, ControlRenderState(
                mode = if (gyro) DrivingMode.GYRO else DrivingMode.TOUCH,
                controls = if (brake) Controls(brake = .5f) else Controls(throttle = .5f)))
            val x = if (gyro && brake) 118 else 362
            val horizontal = fill == PedalFill.TOUCH_BRAKE
            val start = if (horizontal) image.getPixel(290, 35) else image.getPixel(x, 67)
            val end = if (horizontal) image.getPixel(420, 35) else image.getPixel(x, 12)
            assertEquals(reversed, start == Palette.pad)
            assertEquals(!reversed, end == Palette.pad)
        }
        for (fill in PedalFill.entries) {
            check(fill, false)
            display.setInverted(fill, true)
            for (other in PedalFill.entries) check(other, other == fill)
            assertEquals(setOf(fill), PedalDisplay(prefs).inverted)
            display.setInverted(fill, false)
            assertTrue(PedalDisplay(prefs).inverted.isEmpty())
            assertEquals(before, engine.output())
        }
    }
}
