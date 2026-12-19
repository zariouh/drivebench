package com.drivebench.controller

import android.annotation.SuppressLint
import android.content.Context
import android.view.Gravity
import android.view.View
import android.widget.FrameLayout
import android.widget.LinearLayout
import kotlin.math.roundToInt

/** The only outer surface for every Hub page. Page content never chooses window geometry. */
@SuppressLint("ViewConstructor")
internal class ConnectionSheetShell(context: Context) : FrameLayout(context) {
    val content = FrameLayout(context)
    private val body = LinearLayout(context).apply {
        orientation = LinearLayout.VERTICAL
        val inset = HubV2Style.dp(context, HubV2Style.SHEET_PADDING)
        setPadding(inset, HubV2Style.dp(context, 6), inset, inset)
    }

    init {
        background = HubV2Style.shape(context, HubV2Style.surface, HubV2Style.SHEET_RADIUS, true)
        addView(body, LayoutParams(-1, -1))
    }

    fun assemble(header: View, close: View) {
        val target = HubV2Style.dp(context, HubV2Style.TOUCH_TARGET)
        val inset = HubV2Style.dp(context, ConnectionSheetGeometry.CLOSE_INSET_DP)
        header.minimumHeight = HubV2Style.dp(context, 52)
        header.setPaddingRelative(0, 0, target, 0)
        body.addView(header, LinearLayout.LayoutParams(-1, -2))
        body.addView(content, LinearLayout.LayoutParams(-1, 0, 1f))
        addView(close, LayoutParams(target, target, Gravity.TOP or Gravity.END).apply {
            topMargin = inset
            marginEnd = inset
        })
    }
}

internal object ConnectionSheetGeometry {
    const val CLOSE_INSET_DP = 8
    /** Bounds of the pad view in host coordinates. Both cards start at top. */
    data class Pads(val left: Int, val top: Int, val right: Int)
    data class Size(val width: Int, val height: Int, val bottomGap: Int)

    fun fit(usableWidth: Int, usableHeight: Int, density: Float, pads: Pads? = null,
            safeLeft: Int = 0, safeTop: Int = 0): Size {
        val gap = (8 * density).toInt().coerceAtLeast(1).coerceAtMost((usableHeight - 1).coerceAtLeast(0))
        val available = (usableHeight - gap).coerceAtLeast(1)
        val baselineWidth = (usableWidth - 2 * gap).coerceAtLeast(1)
        val baselineHeight = maxOf((available * .82f).toInt(), (256 * density).toInt())
        if (pads == null) return Size(baselineWidth, baselineHeight.coerceAtMost(available), gap)

        // At one corner radius below the sheet top, the full sheet width is opaque.
        // Cover the entire pad top edge there, including both outer corners.
        val side = minOf(pads.left - safeLeft, usableWidth + safeLeft - pads.right).coerceAtLeast(0)
        val width = maxOf(baselineWidth, usableWidth - 2 * side)
        val top = pads.top - safeTop - (HubV2Style.SHEET_RADIUS * density).roundToInt()
        val height = maxOf(baselineHeight, available - top)
        return Size(width, height.coerceAtMost(available), gap)
    }
}

internal object SheetContentPolicy {
    fun canRetry(view:LinkView,selected:String?,saved:Set<String>) =
        view.stage==LinkStage.FAILED && selected!=null && selected in saved
    fun emptyText(view:LinkView):String = when {
        view.stage==LinkStage.FAILED -> "Pair a new PC, or open Connection details for the failure report."
        !view.offlinePractice -> "Connecting securely. Your computer will appear here after authentication."
        else -> "Your computer belongs here.\nPair once with a QR code. Next time, tap its name to connect."
    }
}
