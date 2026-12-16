package com.drivebench.controller

import kotlin.math.roundToInt

internal const val CONTROL_CENTER_TARGET_DP = 48

internal data class ControlCenterLayout(val panelDp: Int, val railDp: Int?) {
    companion object {
        fun fit(availableDp: Int, fontScale: Float): ControlCenterLayout {
            val extraScale = (fontScale - 1f).coerceIn(0f, 1.5f)
            val peek = when {
                availableDp >= 620 -> 56
                availableDp >= 400 -> 24
                else -> 0
            }
            val panel = (availableDp - peek).coerceIn(0, 792)
            val rail = 152 + (56 * extraScale).roundToInt()
            val minimumContent = 332 + (110 * extraScale).roundToInt()
            return ControlCenterLayout(panel, rail.takeIf { panel - it >= minimumContent })
        }

        fun inlineRows(contentDp: Int, fontScale: Float) = contentDp >= 360 && fontScale <= 1.2f

        fun actionsFit(width: Int, first: Int, second: Int, gap: Int) = first + second + gap <= width
    }
}

/** A first small group makes a page usable immediately. Post each remaining group separately so due input can run before more construction. */
internal class ControlCenterPageWork(
    count: Int,
    private val create: (Int) -> Iterator<Unit>,
    private val postNext: (Runnable) -> Unit,
    private val removeNext: (Runnable) -> Unit
) {
    private val built = BooleanArray(count)
    private val stages = arrayOfNulls<Iterator<Unit>>(count)
    private var active = -1
    private val next = Runnable { advance() }

    fun select(index: Int) {
        if (active == index) return
        pause()
        active = index
        if (!built[index]) {
            stages[index] = create(index)
            built[index] = true
            advance()
        } else if (stages[index] != null) {
            postNext(next)
        }
    }

    fun pause() {
        removeNext(next)
        active = -1
    }

    private fun advance() {
        val index = active
        if (index < 0) return
        val work = stages[index] ?: return
        if (work.hasNext()) {
            work.next()
            if (active == index) postNext(next)
        } else {
            stages[index] = null
        }
    }
}
