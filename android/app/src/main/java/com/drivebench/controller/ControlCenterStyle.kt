package com.drivebench.controller

import android.content.Context
import android.content.res.ColorStateList
import android.graphics.Canvas
import android.graphics.Paint
import android.graphics.Typeface
import android.graphics.drawable.ClipDrawable
import android.graphics.drawable.GradientDrawable
import android.graphics.drawable.LayerDrawable
import android.graphics.drawable.StateListDrawable
import android.graphics.drawable.InsetDrawable
import android.graphics.drawable.RippleDrawable
import android.os.Build
import android.text.Layout
import android.view.Gravity
import android.view.View
import android.view.ViewGroup.LayoutParams.MATCH_PARENT
import android.view.ViewGroup.LayoutParams.WRAP_CONTENT
import android.widget.Button
import android.widget.ImageButton
import android.widget.LinearLayout
import android.widget.RadioButton
import android.widget.RadioGroup
import android.widget.SeekBar
import android.widget.Switch
import android.widget.TextView
import androidx.core.view.ViewCompat
import kotlin.math.roundToInt

internal object ControlCenterStyle {
    val rail = Palette.rail
    val panel = Palette.panel
    val surface = Palette.surface
    val quietSurface = Palette.quietSurface
    val line = Palette.line
    val groupLine = Palette.groupLine
    val inset = Palette.inset
    val track = Palette.track
    val text = Palette.text
    val muted = Palette.muted
    val accent = Palette.accent
    val amber = Palette.amber
    internal val selected = Palette.selected
    internal val selectedEdge = Palette.selectedEdge
    private val disabled = Palette.disabled

    const val WORKSPACE_RADIUS = 16
    const val GROUP_INSET = 16
    const val GROUP_GAP = 10
    const val CONTROL_RADIUS = 10
    const val CATEGORY_SP = 23f
    const val GROUP_SP = 16f
    const val LABEL_SP = 15f
    const val SUPPORT_SP = 13f
    const val ACTION_SP = 14f
    const val SIDEBAR_SP = 15f
    const val VALUE_SP = 14f

    private val regular = Palette.regular
    private val medium = Palette.medium
    private val semibold = Palette.semibold
    private val interactive = arrayOf(
        intArrayOf(-android.R.attr.state_enabled),
        intArrayOf(android.R.attr.state_checked),
        intArrayOf(android.R.attr.state_selected),
        intArrayOf()
    )
    private val controlText = ColorStateList(interactive, intArrayOf(disabled, accent, accent, text))
    private val navText = ColorStateList(interactive, intArrayOf(disabled, accent, accent, muted))
    private val primaryText = ColorStateList(interactive, intArrayOf(disabled, Palette.accentInk, Palette.accentInk, Palette.accentInk))
    private val ripple = ColorStateList.valueOf(Palette.ripple)
    private val trackFill = ColorStateList(interactive, intArrayOf(line, track, track, track))
    private val trackProgress = ColorStateList(interactive, intArrayOf(disabled, accent, accent, accent))

    fun dp(context: Context, value: Int) = (value * context.resources.displayMetrics.density).roundToInt()

    fun shape(context: Context, color: Int, radius: Int, stroke: Int? = null) =
        GradientDrawable().apply {
            setColor(color)
            cornerRadius = dp(context, radius).toFloat()
            if (stroke != null) setStroke(dp(context, 1), stroke)
        }

    private fun background(context: Context, navigation: Boolean, primary: Boolean, quiet: Boolean,
                           primaryFill: Int = accent): InsetDrawable {
        val idle = when {
            quiet || navigation -> 0
            primary -> primaryFill
            else -> inset
        }
        val idleEdge = when {
            quiet || navigation -> 0
            primary -> primaryFill
            else -> groupLine
        }
        val outline = if (navigation || quiet) 0 else line
        val content = GradientDrawable().apply {
            cornerRadius = dp(context, CONTROL_RADIUS).toFloat()
            setColor(ColorStateList(interactive, intArrayOf(if (navigation || quiet) 0 else quietSurface,
                selected, selected, idle)))
            setStroke(dp(context, 1), ColorStateList(interactive,
                intArrayOf(outline, selectedEdge, selectedEdge, idleEdge)))
        }
        val mask = shape(context, -1, CONTROL_RADIUS)
        val verticalInset = dp(context, if (navigation) 0 else 2)
        return InsetDrawable(RippleDrawable(ripple, content, mask), 0, verticalInset, 0, verticalInset)
    }

    fun button(context: Context, title: String, navigation: Boolean = false, primary: Boolean = false,
               danger: Boolean = false, action: () -> Unit) = Button(context, null, 0).apply {
        text = title
        textSize = if (navigation) SIDEBAR_SP else ACTION_SP
        typeface = medium
        isAllCaps = false
        minHeight = dp(context, CONTROL_CENTER_TARGET_DP)
        minWidth = dp(context, CONTROL_CENTER_TARGET_DP)
        gravity = if (navigation) Gravity.START or Gravity.CENTER_VERTICAL else Gravity.CENTER
        background = background(context, navigation, primary, quiet = false)
        setPaddingRelative(dp(context, if (navigation) 10 else 14), dp(context, 7),
            dp(context, if (navigation) 10 else 14), dp(context, 7))
        setTextColor(if (navigation) navText else if (primary) primaryText else controlText)
        if (danger) {
            setTextColor(Palette.brake)
            background = InsetDrawable(RippleDrawable(ripple,
                shape(context, inset, CONTROL_RADIUS, Palette.brake), null), 0, dp(context, 2), 0, dp(context, 2))
        }
        setOnClickListener { action() }
    }

    fun recorderAction(button: Button, primary: Boolean, recording: Boolean = false) {
        button.background = background(button.context, navigation = false, primary = primary,
            quiet = false, primaryFill = if (recording) Palette.brake else accent)
        button.setTextColor(if (primary) primaryText else controlText)
    }

    fun close(context: Context, action: () -> Unit) = ImageButton(context).apply {
        setImageResource(R.drawable.ic_settings_close)
        imageTintList = controlText
        contentDescription = context.getString(R.string.control_center_close)
        tooltipText = contentDescription
        minimumWidth = dp(context, CONTROL_CENTER_TARGET_DP)
        minimumHeight = dp(context, CONTROL_CENTER_TARGET_DP)
        background = background(context, navigation = false, primary = false, quiet = true)
        setPadding(0, 0, 0, 0)
        scaleType = android.widget.ImageView.ScaleType.CENTER
        isFocusable = true
        setOnClickListener { action() }
    }

    fun radio(context: Context, title: String) = RadioButton(context, null, 0).apply {
        id = View.generateViewId()
        text = title
        textSize = 13f
        typeface = semibold
        isAllCaps = false
        setButtonDrawable(null)
        isClickable = true
        isFocusable = true
        gravity = Gravity.CENTER
        minHeight = dp(context, CONTROL_CENTER_TARGET_DP)
        minWidth = dp(context, CONTROL_CENTER_TARGET_DP)
        val face = shape(context, 0, 8).apply {
            setColor(ColorStateList(interactive, intArrayOf(0, accent, accent, 0)))
        }
        background = InsetDrawable(RippleDrawable(ripple, face, shape(context, -1, 8)), 0, dp(context, 5), 0, dp(context, 5))
        setPaddingRelative(dp(context, 6), dp(context, 7), dp(context, 6), dp(context, 7))
        setTextColor(ColorStateList(interactive, intArrayOf(disabled, Palette.accentInk, Palette.accentInk, ControlCenterStyle.text)))
    }

    fun heading(context: Context, title: String, size: Float = GROUP_SP) = TextView(context).apply {
        text = title
        textSize = size
        typeface = semibold
        letterSpacing = if (size >= CATEGORY_SP) -0.01f else 0f
        setTextColor(ControlCenterStyle.text)
        ViewCompat.setAccessibilityHeading(this, true)
    }

    fun label(context: Context, title: String, color: Int = text) = TextView(context).apply {
        text = title
        textSize = LABEL_SP
        typeface = medium
        setTextColor(color)
        gravity = Gravity.CENTER_VERTICAL
    }

    fun value(context: Context, initial: String) = TextView(context).apply {
        text = initial
        textSize = VALUE_SP
        typeface = medium
        fontFeatureSettings = "tnum"
        letterSpacing = 0.01f
        setTextColor(accent)
        gravity = Gravity.END or Gravity.CENTER_VERTICAL
    }

    fun note(context: Context, title: String) = TextView(context).apply {
        text = title
        textSize = SUPPORT_SP
        typeface = regular
        setLineSpacing(dp(context, 1).toFloat(), 1f)
        setTextColor(muted)
        setPadding(0, dp(context, 2), 0, dp(context, 4))
    }

    fun divider(context: Context) = View(context).apply { setBackgroundColor(line) }

    fun slider(view: SeekBar) {
        val context = view.context
        val height = dp(context, 4)
        val radius = 2
        val sliderDrawables = LayerDrawable(arrayOf(
            shape(context, track, radius).apply { setColor(trackFill) },
            ClipDrawable(shape(context, accent, radius).apply { setColor(trackProgress) },
                Gravity.START, ClipDrawable.HORIZONTAL)
        )).apply {
            setId(0, android.R.id.background)
            setId(1, android.R.id.progress)
            for (index in 0..1) {
                setLayerHeight(index, height)
                setLayerGravity(index, Gravity.CENTER_VERTICAL or Gravity.FILL_HORIZONTAL)
            }
        }
        fun thumb(outline: Int, center: Int) = shape(context, center, 8, outline).apply {
            setSize(dp(context, 16), dp(context, 16))
            setStroke(dp(context, 2), outline)
        }
        view.minimumHeight = dp(context, CONTROL_CENTER_TARGET_DP)
        view.splitTrack = false
        view.thumbTintList = null
        view.progressTintList = null
        view.progressBackgroundTintList = null
        view.progressDrawable = sliderDrawables
        view.thumb = StateListDrawable().apply {
            addState(intArrayOf(-android.R.attr.state_enabled), thumb(disabled, quietSurface))
            addState(intArrayOf(android.R.attr.state_pressed), thumb(accent, accent))
            addState(intArrayOf(android.R.attr.state_focused), thumb(accent, selected))
            addState(intArrayOf(), thumb(accent, inset))
        }
    }

    fun toggle(view: Switch) {
        val context = view.context
        view.minHeight = dp(context, CONTROL_CENTER_TARGET_DP)
        view.textSize = LABEL_SP
        view.typeface = medium
        view.switchPadding = dp(context, 10)
        view.switchMinWidth = dp(context, 42)
        view.splitTrack = false
        view.setTextColor(controlText)
        view.thumbTintList = null
        view.trackTintList = null
        view.thumbDrawable = InsetDrawable(shape(context, muted, 8).apply {
            setColor(ColorStateList(interactive, intArrayOf(disabled, Palette.accentInk, Palette.accentInk, muted)))
            setSize(dp(context, 16), dp(context, 16))
        }, dp(context, 3))
        view.trackDrawable = shape(context, inset, 12).apply {
            setSize(dp(context, 42), dp(context, 24))
            setColor(ColorStateList(interactive, intArrayOf(quietSurface, accent, accent, inset)))
            setStroke(dp(context, 1), ColorStateList(interactive, intArrayOf(line, selectedEdge, selectedEdge, track)))
        }
    }
}

/** A shared boundary for one related set of controls. */
internal class ControlCenterGroup(context: Context, private val title: String, experimental: Boolean = false) : LinearLayout(context) {
    private val heading = ControlCenterStyle.heading(context, title)
    private val primaryBackground = ControlCenterStyle.shape(context, ControlCenterStyle.surface,
        ControlCenterStyle.WORKSPACE_RADIUS, if (experimental) Palette.experimental else ControlCenterStyle.groupLine)
    private var secondaryBackground: GradientDrawable? = null

    init {
        orientation = VERTICAL
        background = primaryBackground
        val inset = ControlCenterStyle.dp(context, ControlCenterStyle.GROUP_INSET)
        val vertical = ControlCenterStyle.dp(context, 10)
        setPadding(inset, vertical, inset, vertical)
        heading.gravity = Gravity.CENTER_VERTICAL
        heading.minHeight = ControlCenterStyle.dp(context, 36)
        addView(heading, LayoutParams(MATCH_PARENT, WRAP_CONTENT).apply { bottomMargin = ControlCenterStyle.dp(context, 2) })
        if (experimental) heading.setTextColor(ControlCenterStyle.amber)
    }

    fun deemphasize(secondary: Boolean) {
        val next = if (secondary) secondaryBackground ?: ControlCenterStyle.shape(context,
            ControlCenterStyle.quietSurface, ControlCenterStyle.WORKSPACE_RADIUS, ControlCenterStyle.line)
            .also { secondaryBackground = it }
        else primaryBackground
        if (background != next) {
            background = next
            heading.setTextColor(if (secondary) ControlCenterStyle.muted else ControlCenterStyle.text)
        }
    }

    fun addReset(action: () -> Unit) {
        removeView(heading)
        addView(LinearLayout(context).apply {
            gravity = Gravity.CENTER_VERTICAL
            addView(heading, LayoutParams(0, WRAP_CONTENT, 1f))
            addView(ControlCenterStyle.button(context, context.getString(R.string.control_center_reset)) {
                action()
            }.apply {
                contentDescription = context.getString(R.string.control_center_reset_group_accessibility, title)
            }, LayoutParams(WRAP_CONTENT, WRAP_CONTENT).apply { marginStart = ControlCenterStyle.dp(context, 8) })
        }, 0, LayoutParams(MATCH_PARENT, WRAP_CONTENT))
    }
}

/** Size the segments to their labels. Keep their full touch areas when stacking them. */
internal class ControlCenterOptions(context: Context, titles: Array<out String>) : RadioGroup(context) {
    private val gap = ControlCenterStyle.dp(context, 3)
    private var stacked: Boolean? = null
    private val preferredWidth: Int

    init {
        background = ControlCenterStyle.shape(context, ControlCenterStyle.inset, 10, ControlCenterStyle.line)
        setPadding(gap, 0, gap, 0)
        var width = 0
        for (title in titles) {
            val option = ControlCenterStyle.radio(context, title)
            addView(option)
            val textWidth = kotlin.math.ceil(Layout.getDesiredWidth(option.text, option.paint)).toInt()
            width += maxOf(option.minWidth, textWidth + option.paddingLeft + option.paddingRight + 1)
        }
        preferredWidth = width + gap * (titles.size + 1)
    }

    override fun onMeasure(widthMeasureSpec: Int, heightMeasureSpec: Int) {
        val width = MeasureSpec.getSize(widthMeasureSpec)
        val stack = width < preferredWidth
        if (stack != stacked) {
            stacked = stack
            orientation = if (stack) VERTICAL else HORIZONTAL
            for (index in 0 until childCount) getChildAt(index).layoutParams =
                LayoutParams(if (stack) MATCH_PARENT else WRAP_CONTENT, WRAP_CONTENT, if (stack) 0f else 1f).apply {
                    if (index > 0 && !stack) marginStart = gap
                }
        }
        super.onMeasure(widthMeasureSpec, heightMeasureSpec)
    }
}

internal class ControlCenterSliderRow(
    context: Context, title: TextView, private val value: TextView, private val track: SeekBar, val reset: () -> Unit
) : LinearLayout(context) {
    private val labels = LinearLayout(context).apply {
        gravity = Gravity.CENTER_VERTICAL
        addView(title, LayoutParams(0, WRAP_CONTENT, 1f))
        addView(value, LayoutParams(WRAP_CONTENT, WRAP_CONTENT).apply { marginStart = dp(8) })
    }
    init {
        orientation = VERTICAL
        setPadding(0, dp(8), 0, 0)
        addView(labels)
        addView(track, stackedTrack())
    }

    private fun stackedTrack() = LayoutParams(MATCH_PARENT, dp(CONTROL_CENTER_TARGET_DP))
    private fun dp(value: Int) = ControlCenterStyle.dp(context, value)
}

/** A compact pair for short settings actions or the gesture diagram and its accessible text. */
internal class ControlCenterPair(
    context: Context, private val first: View, private val second: View, private val firstWidthDp: Int? = null
) : LinearLayout(context) {
    private var inline: Boolean? = null

    init {
        gravity = Gravity.CENTER_VERTICAL
        addView(first)
        addView(second)
    }

    override fun onMeasure(widthMeasureSpec: Int, heightMeasureSpec: Int) {
        val width = MeasureSpec.getSize(widthMeasureSpec)
        val actions = firstWidthDp == null
        val gap = ControlCenterStyle.dp(context, ControlCenterStyle.GROUP_GAP)
        val horizontal = if (actions && first is Button && second is Button) {
            ControlCenterLayout.actionsFit(width, first.textWidth(), second.textWidth(), gap)
        } else usesInlineRows(width)
        if (horizontal != inline) {
            inline = horizontal
            orientation = if (horizontal) HORIZONTAL else VERTICAL
            first.layoutParams = LayoutParams(firstWidthDp?.let { ControlCenterStyle.dp(context, it) }
                ?: WRAP_CONTENT, WRAP_CONTENT)
            second.layoutParams = when {
                horizontal && !actions -> LayoutParams(0, WRAP_CONTENT, 1f)
                actions -> LayoutParams(WRAP_CONTENT, WRAP_CONTENT)
                else -> LayoutParams(MATCH_PARENT, WRAP_CONTENT)
            }.apply { if (horizontal) marginStart = gap }
        }
        super.onMeasure(widthMeasureSpec, heightMeasureSpec)
    }

    private fun Button.textWidth(): Int = maxOf(minWidth,
        kotlin.math.ceil(Layout.getDesiredWidth(text, paint)).toInt() + compoundPaddingLeft + compoundPaddingRight + 1)
}

private fun View.usesInlineRows(width: Int): Boolean =
    ControlCenterLayout.inlineRows((width / resources.displayMetrics.density).toInt(), resources.configuration.fontScale)

internal class PedalGestureDiagram(context: Context) : View(context) {
    var direction = ThrottleDirection.UP
        set(value) {
            if (value != field) {
                field = value
                invalidate()
            }
        }

    private val head = ControlCenterStyle.dp(context, 6).toFloat()
    private val gutter = ControlCenterStyle.dp(context, 8).toFloat()
    private val originRadius = ControlCenterStyle.dp(context, 3).toFloat()
    private val paint = Paint(Paint.ANTI_ALIAS_FLAG).apply {
        strokeCap = Paint.Cap.ROUND
        strokeJoin = Paint.Join.ROUND
        strokeWidth = ControlCenterStyle.dp(context, 2).toFloat()
    }

    init {
        minimumHeight = ControlCenterStyle.dp(context, 48)
        importantForAccessibility = IMPORTANT_FOR_ACCESSIBILITY_NO
        background = ControlCenterStyle.shape(context, ControlCenterStyle.inset, ControlCenterStyle.CONTROL_RADIUS,
            ControlCenterStyle.line)
    }

    override fun onMeasure(widthMeasureSpec: Int, heightMeasureSpec: Int) {
        setMeasuredDimension(MeasureSpec.getSize(widthMeasureSpec), resolveSize(minimumHeight, heightMeasureSpec))
    }

    override fun onDraw(canvas: Canvas) {
        super.onDraw(canvas)
        val finger = width * .76f
        val brake = width * .24f
        val low = height * .76f
        val high = height * .24f
        val start = if (direction == ThrottleDirection.UP) low else high
        val throttle = if (direction == ThrottleDirection.UP) high else low
        val gap = if (direction == ThrottleDirection.UP) head else -head
        paint.color = ControlCenterStyle.muted
        canvas.drawCircle(finger, start, originRadius, paint)
        paint.color = ControlCenterStyle.accent
        arrow(canvas, finger, start - (gap / 2), finger, throttle, 0f, gap)
        paint.color = ControlCenterStyle.amber
        arrow(canvas, finger - gutter, throttle, brake, throttle, head, 0f)
        paint.color = ControlCenterStyle.accent
        arrow(canvas, brake, throttle + gap * 1.65f, finger - gutter,
            throttle + gap * 1.65f, -head, 0f)
    }

    private fun arrow(canvas: Canvas, fromX: Float, fromY: Float, x: Float, y: Float, dx: Float, dy: Float) {
        canvas.drawLine(fromX, fromY, x, y, paint)
        canvas.drawLine(x, y, x + dx - dy / 2, y + dy + dx / 2, paint)
        canvas.drawLine(x, y, x + dx + dy / 2, y + dy - dx / 2, paint)
    }
}
