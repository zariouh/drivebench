package com.drivebench.controller

import android.graphics.Bitmap
import android.graphics.Canvas
import android.graphics.Color
import android.os.Looper
import android.view.View
import android.view.ViewGroup
import android.widget.Button
import android.widget.ScrollView
import android.widget.TextView
import androidx.core.view.descendants
import org.junit.Assert.*
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.Robolectric
import org.robolectric.RobolectricTestRunner
import org.robolectric.RuntimeEnvironment
import org.robolectric.Shadows.shadowOf
import org.robolectric.annotation.Config
import org.robolectric.annotation.GraphicsMode

@RunWith(RobolectricTestRunner::class)
@Config(sdk = [34], qualifiers = "w480dp-h240dp-land-mdpi")
@GraphicsMode(GraphicsMode.Mode.NATIVE)
class ScannerUiTest {
    private fun View.place(w: Int, h: Int) {
        layoutDirection = View.LAYOUT_DIRECTION_LTR
        measure(View.MeasureSpec.makeMeasureSpec(w, View.MeasureSpec.EXACTLY),
            View.MeasureSpec.makeMeasureSpec(h, View.MeasureSpec.EXACTLY))
        layout(0, 0, w, h)
    }

    @Test fun centeredGuideAndAccessibleCancel() = scanner(864, 390)
    @Test fun compactScannerWithLargeText() {
        RuntimeEnvironment.setFontScale(2f)
        scanner(320, 180)
    }

    private fun scanner(w: Int, h: Int) {
        val context = RuntimeEnvironment.getApplication()
        var cancelled = false
        val root = ScannerLayout(context, View(context)) { cancelled = true }
        root.place(w, h)
        val guide = root.guide
        val box = guide.window
        assertEquals(guide.width / 2f, box.centerX(), .01f)
        assertEquals(guide.height / 2f, box.centerY(), .01f)
        assertEquals(box.width(), box.height(), .01f)
        assertTrue(box.width() > 80 && box.left > 0 && box.top > 0)
        val image = Bitmap.createBitmap(guide.width, guide.height, Bitmap.Config.ARGB_8888)
        guide.draw(Canvas(image))
        assertEquals(0, image.getPixel(guide.width / 2, guide.height / 2))
        assertTrue(Color.alpha(image.getPixel(1, 1)) > 100)
        assertTrue(Color.green(image.getPixel(box.left.toInt(), box.top.toInt())) > 100)
        assertEquals(View.IMPORTANT_FOR_ACCESSIBILITY_NO, guide.importantForAccessibility)
        assertEquals(View.ACCESSIBILITY_LIVE_REGION_POLITE, root.message.accessibilityLiveRegion)
        val scroll = root.message.parent as ScrollView
        val bar = scroll.parent as ViewGroup
        val cancel = root.cancel
        fun checkBounds() {
            assertTrue(guide.height >= 96 && guide.height <= bar.top)
            assertTrue(cancel.width in 48..minOf(160, w * 2 / 5) && cancel.height >= 48)
            assertEquals(w - 12, cancel.right)
            assertTrue(scroll.width > 0 && scroll.right < cancel.left && cancel.bottom <= bar.height)
            assertTrue(cancel.layout.height <= cancel.height - cancel.compoundPaddingTop - cancel.compoundPaddingBottom)
            assertTrue(cancel.isClickable && cancel.isFocusable && cancel.text.isNotEmpty())
        }
        checkBounds()
        root.message.text = "Camera permission was not granted. Cancel and use Paste pairing text instead."
        root.place(w, h)
        checkBounds()
        if (root.message.height > scroll.height) {
            scroll.scrollTo(0, root.message.height)
            assertEquals(root.message.height, scroll.scrollY + scroll.height)
        }
        cancel.performClick()
        assertTrue(cancelled)
    }

    @Test fun advancedTitleAndTypography() = advanced(480, 240)

    @Test fun compactAdvancedWithLargeText() {
        RuntimeEnvironment.setFontScale(2f)
        advanced(360, 220)
    }

    private fun advanced(width: Int, height: Int) {
        val controller = Robolectric.buildActivity(MainActivity::class.java).create()
        try {
            val activity = controller.get()
            val host = activity.findViewById<ViewGroup>(android.R.id.content).getChildAt(0) as ViewGroup
            host.place(width, height)
            fun select(name: String) {
                host.descendants.first { it.contentDescription == name }.performClick()
                shadowOf(Looper.getMainLooper()).idle()
                host.place(width, height)
            }
            select("Control Center")
            select("Advanced & Diagnostics")
            val views = host.descendants.filterIsInstance<TextView>()
            val nav = views.filterIsInstance<Button>().single { it.text == "Advanced" }
            assertTrue(nav.isSelected && nav.compoundDrawablesRelative[0] != null)
            val title = views.single { it.text == "Advanced & Diagnostics" }
            assertTrue(title.isAccessibilityHeading)
            assertTrue(title.layout.height <= title.height)
            val header = title.parent as ViewGroup
            assertTrue(title.right <= header.getChildAt(1).left)
            assertTrue((header.parent as ViewGroup).height - header.height >= 48)
            if (RuntimeEnvironment.getFontScale() != 1f) return
            assertEquals(23f, title.textSize, .01f)
            assertEquals(16f, ControlCenterStyle.heading(activity, "Group").textSize, .01f)
            assertEquals(15f, ControlCenterStyle.label(activity, "Label").textSize, .01f)
            assertEquals(13f, ControlCenterStyle.note(activity, "Note").textSize, .01f)
            assertEquals(14f, ControlCenterStyle.value(activity, "Value").textSize, .01f)
        } finally {
            controller.destroy()
        }
    }
}
