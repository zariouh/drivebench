package com.drivebench.controller

import android.content.Context
import android.graphics.Canvas
import android.graphics.Paint
import android.graphics.RectF
import android.view.Gravity
import android.view.View
import android.widget.FrameLayout
import android.widget.LinearLayout
import android.widget.ScrollView
import androidx.core.view.ViewCompat
import androidx.core.view.WindowInsetsCompat

internal class ScannerLayout(context: Context, preview: View, onCancel: () -> Unit) : LinearLayout(context) {
    private fun dp(value: Int) = ControlCenterStyle.dp(context, value)
    val guide = ScannerGuide(context)
    val message = HubV2Style.label(context, context.getString(R.string.scanner_instruction),
        15f, 500, Palette.text).apply {
        accessibilityLiveRegion = ACCESSIBILITY_LIVE_REGION_POLITE
    }
    val cancel = ControlCenterStyle.button(context, context.getString(android.R.string.cancel), action = onCancel)

    init {
        orientation = VERTICAL
        setBackgroundColor(Palette.asphalt)
        ViewCompat.setOnApplyWindowInsetsListener(this) { _, insets ->
            val safe = insets.getInsets(WindowInsetsCompat.Type.systemBars() or
                WindowInsetsCompat.Type.displayCutout() or WindowInsetsCompat.Type.mandatorySystemGestures())
            setPadding(safe.left, safe.top, safe.right, safe.bottom)
            insets
        }
        addView(FrameLayout(context).apply {
            preview.importantForAccessibility = IMPORTANT_FOR_ACCESSIBILITY_NO
            addView(preview, FrameLayout.LayoutParams(-1, -1))
            addView(guide, FrameLayout.LayoutParams(-1, -1))
        }, LayoutParams(-1, 0, 1f))

        // Long permission errors can scroll independently of the preview and Cancel.
        val instructions = object : ScrollView(context) {
            override fun onMeasure(widthMeasureSpec: Int, heightMeasureSpec: Int) {
                val limit = maxOf(dp(48), MeasureSpec.getSize(heightMeasureSpec) / 3)
                super.onMeasure(widthMeasureSpec, MeasureSpec.makeMeasureSpec(limit, MeasureSpec.AT_MOST))
            }
        }.apply { addView(message) }
        addView(LinearLayout(context).apply {
            gravity = Gravity.CENTER_VERTICAL
            layoutDirection = LAYOUT_DIRECTION_LTR // Keep Cancel within right-thumb reach in either locale.
            setPadding(dp(12), dp(4), dp(12), dp(4))
            addView(instructions, LayoutParams(0, -2, 1f).apply { rightMargin = dp(12) })
            addView(cancel, LayoutParams(-2, -2))
        }, LayoutParams(-1, -2))
    }

    override fun onMeasure(widthMeasureSpec: Int, heightMeasureSpec: Int) {
        val available = MeasureSpec.getSize(widthMeasureSpec) - paddingLeft - paddingRight
        val limit = (available * 2 / 5).coerceIn(dp(48), dp(160))
        if (cancel.maxWidth != limit) cancel.maxWidth = limit
        super.onMeasure(widthMeasureSpec, heightMeasureSpec)
    }
}

/** Visual guide only. The analyzer continues to receive the full frame. */
internal class ScannerGuide(context: Context) : View(context) {
    val window = RectF()
    private val marker = Paint(Paint.ANTI_ALIAS_FLAG).apply {
        color = Palette.accent
        strokeWidth = 2f * resources.displayMetrics.density
        strokeCap = Paint.Cap.ROUND
    }

    init { importantForAccessibility = IMPORTANT_FOR_ACCESSIBILITY_NO }

    override fun onSizeChanged(w: Int, h: Int, oldw: Int, oldh: Int) {
        val radius = minOf(w, h) * .42f
        window.set(w / 2f - radius, h / 2f - radius, w / 2f + radius, h / 2f + radius)
    }

    override fun onDraw(canvas: Canvas) {
        canvas.save()
        canvas.clipOutRect(window)
        canvas.drawColor(Palette.scrim)
        canvas.restore()
        val arm = minOf(window.width() * .13f, marker.strokeWidth * 12)
        fun corner(x: Float, y: Float, dx: Float, dy: Float) {
            canvas.drawLine(x, y, x + dx, y, marker)
            canvas.drawLine(x, y, x, y + dy, marker)
        }
        corner(window.left, window.top, arm, arm)
        corner(window.right, window.top, -arm, arm)
        corner(window.left, window.bottom, arm, -arm)
        corner(window.right, window.bottom, -arm, -arm)
    }
}
