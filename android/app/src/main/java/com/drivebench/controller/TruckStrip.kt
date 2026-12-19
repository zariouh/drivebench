package com.drivebench.controller

import android.content.Context
import android.graphics.Typeface
import android.graphics.drawable.InsetDrawable
import android.graphics.drawable.StateListDrawable
import android.util.TypedValue
import android.view.Gravity
import android.view.View
import android.widget.FrameLayout
import android.widget.ImageView
import android.widget.LinearLayout
import android.widget.TextView

private const val MINT = 0xff76e1c3
private const val AMBER = 0xffe7c18e
private const val RED = 0xffe99595
private const val MUTED = 0xffb5c9db

private data class Action(val label: String, val description: String, val icon: Int,
                          val key: XboxKey?, val tint: Long = 0xffdbe8f1,
                          val gesture: DigitalGesture = DigitalGesture.TAP)

private val primary = listOf(
    Action("LEFT", "Left indicator", R.drawable.ic_drive_left, XboxKey.LEFT, MINT),
    Action("HORN", "Horn", R.drawable.ic_drive_horn, XboxKey.LB, gesture = DigitalGesture.HOLD),
    Action("RIGHT", "Right indicator", R.drawable.ic_drive_right, XboxKey.RIGHT, MINT),
    Action("CRUISE", "Cruise control", R.drawable.ic_drive_cruise, XboxKey.Y),
    Action("ENG. BRAKE", "Engine brake toggle", R.drawable.ic_drive_enginebrake, XboxKey.RB, AMBER),
    Action("PARK", "Parking brake", R.drawable.ic_drive_park, XboxKey.B, RED),
    Action("MORE", "More Simulation controls", R.drawable.ic_drive_more, null, MUTED)
)
private val secondary = listOf(
    Action("BACK", "Back to primary controls", R.drawable.ic_drive_back, null, MUTED),
    Action("LIGHTS", "Headlights", R.drawable.ic_drive_lights, XboxKey.X),
    Action("WIPERS", "Wipers", R.drawable.ic_drive_wipers, XboxKey.UP),
    Action("HAZARDS", "Hazard lights", R.drawable.ic_drive_hazards, XboxKey.DOWN, AMBER),
    Action("CAMERA", "Change camera", R.drawable.ic_drive_camera, XboxKey.VIEW),
    Action("ENGINE", "Start or stop engine", R.drawable.ic_drive_power, XboxKey.L3),
    Action("TRAILER", "Attach or detach trailer", R.drawable.ic_drive_trailer, XboxKey.R3),
    Action("ACTIVATE", "Activate or enter", R.drawable.ic_drive_activate, XboxKey.A, MINT)
)

/** Two pre-sized sibling rows. Flipping visibility never changes the pad's layout parameters. */
internal class TruckStrip(context: Context, compact: Boolean,
                          target: (XboxKey, DigitalGesture) -> DigitalTouchTarget,
                          private val retirePage: () -> Unit) : FrameLayout(context) {
    private enum class State { PRACTICE, WAITING, LIVE, UNSUPPORTED }
    private var state: State? = null
    private var page = 0
    private var bottomObstruction = 0
    private val targets = mutableListOf<Pair<View, DigitalTouchTarget>>()
    val buttonHeight = ((if (compact) 54 else 62) * resources.displayMetrics.density).toInt()
    private val rows = listOf(primary, secondary).mapIndexed { index, actions ->
        LinearLayout(context).apply {
            isMotionEventSplittingEnabled = true
            isBaselineAligned = false
            clipChildren = false
            visibility = if (index == 0) VISIBLE else INVISIBLE
            actions.forEachIndexed { i, action ->
                val button = keyView(action, compact)
                if (action.key == null) {
                    button.setOnClickListener {
                        if (page == index && visibility == VISIBLE) changePage()
                    }
                } else {
                    val listener = target(action.key, action.gesture)
                    listener.bind(button)
                    targets.add(button to listener)
                }
                addView(button, LinearLayout.LayoutParams(0, -1, 1f).apply {
                    if (i != 0) marginStart = dp(4)
                })
            }
        }.also { addView(it, LayoutParams(-1, -1)) }
    }
    private val explanation = ControlCenterStyle.note(context, context.getString(R.string.truck_update)).apply {
        gravity = Gravity.CENTER
        visibility = INVISIBLE
    }

    init {
        isMotionEventSplittingEnabled = true
        clipChildren = false
        clipToPadding = false
        addView(explanation, LayoutParams(-1, -1))
    }

    private fun dp(size: Int) = ControlCenterStyle.dp(context, size)

    // Keep the row and its hit boxes at their original height. Only the faces
    // continue underneath a visible navigation bar or bottom display cutout.
    fun avoidNavigationBar(bottom: Int) {
        if (bottomObstruction == bottom) return
        bottomObstruction = bottom
        val extension = (bottom + dp(48) - buttonHeight).coerceIn(0, bottom)
        val extensionChanged = extension != paddingBottom
        setPadding(0, 0, 0, extension)
        layoutParams.height = buttonHeight + extension
        explanation.setPadding(0, dp(2), 0, bottom - extension + dp(4))
        rows.forEachIndexed { index, row ->
            val actions = if (index == 0) primary else secondary
            actions.forEachIndexed { i, action ->
                val key = row.getChildAt(i)
                if (extensionChanged) key.background = buttonFace(action)
                key.setPadding(0, 0, 0, bottom - extension)
            }
        }
    }

    private fun buttonFace(action: Action): StateListDrawable {
        val nav = action.key == null
        val radius = dp(10).toFloat()
        fun face(fill: Int, border: Int) = InsetDrawable(
            ControlCenterStyle.shape(context, fill, 10, border).apply {
                cornerRadii = floatArrayOf(radius, radius, radius, radius, 0f, 0f, 0f, 0f)
            }, 0, 0, 0, -paddingBottom - dp(1))
        return StateListDrawable().apply {
            addState(intArrayOf(android.R.attr.state_pressed), face(0xff3a5360.toInt(), action.tint.toInt()))
            addState(intArrayOf(), face((if (nav) 0xff172632 else 0xff21323f).toInt(),
                (if (nav) 0xff405969 else 0xff405460).toInt()))
        }
    }

    private fun keyView(action: Action, compact: Boolean) = LinearLayout(context).apply {
        orientation = LinearLayout.VERTICAL
        gravity = Gravity.CENTER
        val color = action.tint.toInt()
        contentDescription = action.description
        isClickable = true
        background = buttonFace(action)
        setPadding(0, 0, 0, 0)
        val size = dp(if (compact) 21 else 23)
        addView(ImageView(context).apply {
            setImageResource(action.icon)
            setColorFilter(color)
        }, LinearLayout.LayoutParams(size, size))
        addView(TextView(context).apply {
            text = action.label
            setTextColor(color)
            gravity = Gravity.CENTER
            includeFontPadding = false
            typeface = Typeface.create("sans-serif-medium", Typeface.NORMAL)
            maxLines = 1
            setAutoSizeTextTypeUniformWithConfiguration(7, if (compact) 9 else 10, 1, TypedValue.COMPLEX_UNIT_SP)
        }, LinearLayout.LayoutParams(-1, dp(16)).apply { topMargin = dp(if (compact) 3 else 5) })
    }

    fun cancelTouches() {
        for ((view, listener) in targets) listener.cancel(view)
    }

    private fun changePage() {
        retirePage()
        cancelTouches()
        rows[page].visibility = INVISIBLE
        page = 1 - page
        // Compare event uptime directly. The elapsed-time conversion deliberately
        // rounds down for freshness and cannot resolve the first distinct tick.
        val boundary = android.os.SystemClock.uptimeMillis()
        for ((view, target) in targets) target.enterPage(view.parent === rows[page], boundary)
        rows[page].visibility = VISIBLE
    }

    fun update(connection: LinkView, supported: Boolean, interactive: Boolean) {
        val next = when {
            connection.connected && !supported -> State.UNSUPPORTED
            !interactive -> State.WAITING
            connection.offlinePractice -> State.PRACTICE
            connection.armed && connection.ready && connection.sync && connection.phase == DrivePhase.DRIVING -> State.LIVE
            else -> State.WAITING
        }
        if (next == state) return
        cancelTouches()
        state = next
        explanation.visibility = if (next == State.UNSUPPORTED) VISIBLE else INVISIBLE
        rows[page].visibility = if (next == State.UNSUPPORTED) INVISIBLE else VISIBLE
        for ((view, listener) in targets) {
            view.isEnabled = next == State.LIVE || next == State.PRACTICE
            view.alpha = if (view.isEnabled) 1f else .45f
            // Offline uses only Android's local pressed drawable, with no path to a session.
            view.setOnTouchListener(if (next == State.LIVE) listener else null)
        }
    }
}
