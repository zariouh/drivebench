package com.drivebench.controller

import android.annotation.SuppressLint
import android.content.Context
import android.os.Handler
import android.view.Gravity
import android.view.View
import android.view.ViewGroup
import android.view.ViewGroup.LayoutParams.MATCH_PARENT
import android.view.ViewGroup.LayoutParams.WRAP_CONTENT
import android.view.animation.AnimationUtils
import android.widget.Button
import android.widget.FrameLayout
import android.widget.HorizontalScrollView
import android.widget.LinearLayout
import android.widget.ScrollView
import android.widget.TextView
import androidx.core.view.ViewCompat

/** In-window modal workspace. The scrim consumes touches outside the workspace. */
@SuppressLint("ViewConstructor")
internal class ControlCenterPanel(context: Context, private val ui: Handler, private val sections: List<Section>) : FrameLayout(context) {
    class Section(val title: Int, val compactTitle: Int, val icon: Int, val build: (LinearLayout) -> Sequence<Unit>)

    private val unifiedBackground = ControlCenterStyle.shape(context, ControlCenterStyle.panel,
        0, ControlCenterStyle.line)
    private val workspace = LinearLayout(context).apply {
        background = unifiedBackground
        clipToOutline = true
    }
    private lateinit var title: TextView
    private lateinit var closeSettings: View
    private val navigation = LinearLayout(context)
    private lateinit var rail: LinearLayout
    private lateinit var navigationTitle: TextView
    private lateinit var railScroll: ScrollView
    private lateinit var compactScroll: HorizontalScrollView
    private lateinit var navigationFrame: FrameLayout
    private val pages = FrameLayout(context)
    private val detail = LinearLayout(context)

    private fun prepareHeader() = detail.apply {
        title = ControlCenterStyle.heading(context, "", ControlCenterStyle.CATEGORY_SP)
        closeSettings = ControlCenterStyle.close(context) { dismiss() }
        orientation = LinearLayout.VERTICAL
        addView(FrameLayout(context).apply {
            setPadding(dp(8), dp(4), dp(8), dp(4))
            title.compoundDrawablePadding = dp(8)
            addView(title, FrameLayout.LayoutParams(WRAP_CONTENT, WRAP_CONTENT,
                Gravity.START or Gravity.CENTER_VERTICAL).apply {
                marginStart = dp(8)
                marginEnd = closeSettings.minimumWidth + dp(8)
            })
            addView(closeSettings, FrameLayout.LayoutParams(WRAP_CONTENT, WRAP_CONTENT,
                Gravity.END or Gravity.CENTER_VERTICAL))
        })
        addView(pages, LinearLayout.LayoutParams(MATCH_PARENT, 0, 1f))
    }
    private val navigationFont = android.graphics.Typeface.create(Palette.regular, android.graphics.Typeface.BOLD)
    private val buttons = ArrayList<Button>(sections.size)
    private val iconColors = android.content.res.ColorStateList(
        arrayOf(intArrayOf(android.R.attr.state_selected), intArrayOf()),
        intArrayOf(ControlCenterStyle.accent, ControlCenterStyle.muted)
    )

    private fun addNavigationButton(index: Int) {
        val section = sections[index]
        val button = ControlCenterStyle.button(context, context.getString(section.title), navigation = true) {
            select(index)
        }.apply {
            typeface = navigationFont
            val icon = requireNotNull(context.getDrawable(section.icon)).mutate()
            icon.setTintList(iconColors)
            icon.setBounds(0, 0, dp(18), dp(18))
            compoundDrawablePadding = dp(10)
            setCompoundDrawablesRelative(icon, null, null, null)
            contentDescription = text
        }
        buttons.add(button)
        navigation.addView(button)
    }

    private val sectionViews = arrayOfNulls<ScrollView>(sections.size)
    private val builder = ControlCenterPageWork(sections.size, ::createPage, { ui.post(it) }, ui::removeCallbacks)
    private var current = -1
    private var geometry: ControlCenterLayout? = null
    private var report: LinearLayout? = null
    private var previousReportFocus: View? = null
    private var dismissed = false
    var onDismiss: (() -> Unit)? = null

    init {
        setBackgroundColor(Palette.scrim)
        isClickable = true
        importantForAccessibility = IMPORTANT_FOR_ACCESSIBILITY_NO
    }

    private fun prepareNavigation() {
        rail = LinearLayout(context).apply {
            orientation = LinearLayout.VERTICAL
            setPadding(dp(8), dp(8), dp(8), dp(8))
        }
        navigationTitle = ControlCenterStyle.heading(context, context.getString(R.string.control_center_navigation),
            ControlCenterStyle.CATEGORY_SP).apply {
            gravity = Gravity.CENTER
            minHeight = dp(40)
            visibility = GONE
        }
        rail.addView(navigationTitle, LinearLayout.LayoutParams(MATCH_PARENT, WRAP_CONTENT).apply {
            bottomMargin = dp(8)
        })
        railScroll = ScrollView(context).apply {
            isVerticalScrollBarEnabled = false
            addView(rail)
        }
        compactScroll = HorizontalScrollView(context).apply {
            isHorizontalScrollBarEnabled = false
            setPadding(dp(6), 0, dp(6), 0)
        }
        navigationFrame = FrameLayout(context).apply {
            setBackgroundColor(ControlCenterStyle.rail)
            addView(railScroll, LayoutParams(MATCH_PARENT, MATCH_PARENT))
            addView(compactScroll, LayoutParams(MATCH_PARENT, WRAP_CONTENT))
        }
        workspace.addView(navigationFrame)
        workspace.addView(detail)
    }

    // The attached scrim owns input immediately. Build the navigation off-tree, yielding
    // to due main-queue work between icons. Never expose a partially built navigation rail.
    private val opening = Runnable { advanceOpening() }

    fun enter() {
        ui.post(opening)
    }

    private fun advanceOpening() {
        if (dismissed) return
        if (!::navigationFrame.isInitialized) {
            prepareNavigation()
            ui.post(opening)
            return
        }
        if (!::title.isInitialized) {
            prepareHeader()
            ui.post(opening)
            return
        }
        if (buttons.size < sections.size) {
            addNavigationButton(buttons.size)
            ui.post(opening)
            return
        }
        if (sectionViews[0] == null) {
            // Build the first controls off-tree. Queue attachment ahead of the
            // builder's continuation so later groups cannot delay first display.
            ui.post(opening)
            builder.select(0)
            return
        }
        addView(workspace, LayoutParams(WRAP_CONTENT, MATCH_PARENT, Gravity.END))
        select(0)
        workspace.startAnimation(AnimationUtils.loadAnimation(context, R.anim.control_center_enter))
        closeSettings.requestFocus()
    }

    private var separated = false

    private fun separateSurfaces(split: Boolean) {
        if (split == separated) return
        separated = split
        clipToPadding = !split
        navigationTitle.visibility = if (split) VISIBLE else GONE
        // Center the icon and title as a single unit, independently of Close.
        (title.layoutParams as FrameLayout.LayoutParams).apply {
            gravity = if (split) Gravity.CENTER else Gravity.START or Gravity.CENTER_VERTICAL
            marginStart = if (split) marginEnd else dp(8)
        }
        workspace.background = if (split) null else unifiedBackground
        workspace.clipToOutline = !split
        // Physical panel order is fixed. Keep each section's own text and controls in locale order.
        workspace.layoutDirection = if (split) LAYOUT_DIRECTION_LTR else LAYOUT_DIRECTION_INHERIT
        val childDirection = if (split) layoutDirection else LAYOUT_DIRECTION_INHERIT
        navigationFrame.layoutDirection = childDirection
        detail.layoutDirection = childDirection
        navigationFrame.clipToOutline = split
        detail.clipToOutline = split
        if (split) {
            val radius = ControlCenterStyle.WORKSPACE_RADIUS
            navigationFrame.background = ControlCenterStyle.shape(context, ControlCenterStyle.rail,
                radius, ControlCenterStyle.line)
            detail.background = ControlCenterStyle.shape(context, ControlCenterStyle.panel,
                radius, ControlCenterStyle.line)
        } else {
            navigationFrame.setBackgroundColor(ControlCenterStyle.rail)
            detail.background = null
        }
    }

    override fun onMeasure(widthMeasureSpec: Int, heightMeasureSpec: Int) {
        if (workspace.parent == null) {
            super.onMeasure(widthMeasureSpec, heightMeasureSpec)
            return
        }
        val available = (MeasureSpec.getSize(widthMeasureSpec) - paddingLeft - paddingRight).coerceAtLeast(0)
        val next = ControlCenterLayout.fit(
            (available / resources.displayMetrics.density).toInt(), resources.configuration.fontScale
        )
        if (next != geometry) {
            geometry = next
            val wide = next.railDp != null
            report?.layoutParams?.width = dp(next.panelDp)
            workspace.orientation = if (wide) LinearLayout.HORIZONTAL else LinearLayout.VERTICAL
            navigation.orientation = if (wide) LinearLayout.VERTICAL else LinearLayout.HORIZONTAL
            railScroll.visibility = if (wide) VISIBLE else GONE
            compactScroll.visibility = if (wide) GONE else VISIBLE
            val parent = if (wide) rail else compactScroll
            if (navigation.parent != parent) {
                (navigation.parent as? ViewGroup)?.removeView(navigation)
                parent.addView(navigation, ViewGroup.LayoutParams(if (wide) MATCH_PARENT else WRAP_CONTENT, WRAP_CONTENT))
            }
            navigationFrame.layoutParams = if (wide) {
                LinearLayout.LayoutParams(dp(checkNotNull(next.railDp)), MATCH_PARENT)
            } else LinearLayout.LayoutParams(MATCH_PARENT, WRAP_CONTENT)
            detail.layoutParams = if (wide) LinearLayout.LayoutParams(0, MATCH_PARENT, 1f)
                else LinearLayout.LayoutParams(MATCH_PARENT, 0, 1f)
            buttons.forEachIndexed { i, button ->
                val label = context.getString(sections[i].compactTitle)
                if (button.text != label) button.text = label
                button.layoutParams = LinearLayout.LayoutParams(if (wide) MATCH_PARENT else WRAP_CONTENT, WRAP_CONTENT).apply {
                    if (!wide && i != 0) marginStart = dp(2)
                }
            }
        }
        // Pay for the rail offset and extra width entirely from the gap.
        val unifiedWidth = dp(next.panelDp)
        val offset = dp(30)
        val growth = dp(12)
        val gap = available - unifiedWidth - offset - growth
        val split = next.railDp != null && gap >= dp(16)
        separateSurfaces(split)
        val railParams = navigationFrame.layoutParams as LinearLayout.LayoutParams
        railParams.leftMargin = if (split) offset else 0
        if (next.railDp != null) railParams.width = dp(next.railDp) + if (split) growth else 0
        (detail.layoutParams as LinearLayout.LayoutParams).leftMargin = if (split) gap else 0

        // Extend only the surfaces into the system bar area. Keep both scrolling viewports safe.
        val bottom = if (split) paddingBottom else 0
        (workspace.layoutParams as LayoutParams).apply {
            width = if (split) available else unifiedWidth
            bottomMargin = -bottom
        }
        if (navigationFrame.paddingBottom != bottom) {
            navigationFrame.setPadding(0, 0, 0, bottom)
            detail.setPadding(0, 0, 0, bottom)
        }
        super.onMeasure(widthMeasureSpec, heightMeasureSpec)
    }

    private fun createPage(index: Int): Iterator<Unit> {
        val content = LinearLayout(context).apply {
            orientation = LinearLayout.VERTICAL
            setPadding(dp(12), 0, dp(12), dp(12))
        }
        sectionViews[index] = ScrollView(context).apply {
            isFillViewport = true
            visibility = GONE
            addView(content, LayoutParams(MATCH_PARENT, WRAP_CONTENT))
            pages.addView(this, LayoutParams(MATCH_PARENT, MATCH_PARENT))
        }
        return sections[index].build(content).iterator()
    }

    private fun select(index: Int) {
        if (dismissed || report != null || current == index) return
        builder.select(index)
        sectionViews.getOrNull(current)?.visibility = GONE
        current = index
        title.setText(sections[index].title)
        val icon = requireNotNull(context.getDrawable(sections[index].icon)).mutate().apply {
            setTint(ControlCenterStyle.accent)
            setBounds(0, 0, dp(20), dp(20))
        }
        title.setCompoundDrawablesRelative(icon, null, null, null)
        ViewCompat.setAccessibilityPaneTitle(workspace, title.text)
        buttons.forEachIndexed { i, button -> button.isSelected = i == index }
        sectionViews[index]?.visibility = VISIBLE
    }

    fun showReport(title: String, content: String, copy: () -> Unit, export: (() -> Unit)?) {
        if (dismissed || report != null) return
        builder.pause()
        previousReportFocus = findFocus()
        val back = ControlCenterStyle.button(context, context.getString(R.string.control_center_back)) { goBack() }
        val copyButton = ControlCenterStyle.button(context, context.getString(R.string.control_center_copy)) {
            copy()
            goBack()
        }
        val details = LinearLayout(context).apply {
            orientation = LinearLayout.VERTICAL
            background = ControlCenterStyle.shape(context, ControlCenterStyle.panel,
                0, ControlCenterStyle.line)
            ViewCompat.setAccessibilityPaneTitle(this, title)
            addView(header(ControlCenterStyle.heading(context, title, ControlCenterStyle.CATEGORY_SP), copyButton, back))
            addView(ScrollView(context).apply {
                isFillViewport = true
                addView(LinearLayout(context).apply {
                    orientation = LinearLayout.VERTICAL
                    setPadding(dp(16), dp(8), dp(16), dp(16))
                    if (export != null) addView(ControlCenterStyle.button(context,
                        context.getString(R.string.control_center_export_diagnostics), action = export),
                        LinearLayout.LayoutParams(WRAP_CONTENT, WRAP_CONTENT))
                    addView(TextView(context).apply {
                        text = content
                        textSize = 14f
                        setTextColor(ControlCenterStyle.text)
                    })
                })
            }, LinearLayout.LayoutParams(MATCH_PARENT, 0, 1f))
        }
        workspace.visibility = GONE
        report = details
        addView(details, LayoutParams(geometry?.let { dp(it.panelDp) } ?: WRAP_CONTENT, MATCH_PARENT, Gravity.END))
        back.requestFocus()
    }

    fun goBack() {
        val details = report
        if (details == null) {
            dismiss()
        } else {
            removeView(details)
            report = null
            workspace.visibility = VISIBLE
            builder.select(current)
            (previousReportFocus ?: closeSettings).requestFocus()
            previousReportFocus = null
        }
    }

    fun dismiss() {
        if (dismissed) return
        dismissed = true
        ui.removeCallbacks(opening)
        builder.pause()
        val callback = onDismiss
        onDismiss = null
        callback?.invoke()
    }

    override fun onDetachedFromWindow() {
        ui.removeCallbacks(opening)
        builder.pause()
        super.onDetachedFromWindow()
    }

    private fun header(heading: TextView, vararg actions: View) = LinearLayout(context).apply {
        gravity = Gravity.CENTER_VERTICAL
        setPadding(dp(16), dp(4), dp(8), dp(4))
        addView(heading, LinearLayout.LayoutParams(0, WRAP_CONTENT, 1f).apply { marginEnd = dp(8) })
        actions.forEachIndexed { index, action ->
            addView(action, LinearLayout.LayoutParams(WRAP_CONTENT, WRAP_CONTENT).apply {
                if (index != 0) marginStart = dp(4)
            })
        }
    }

    private fun dp(value: Int) = ControlCenterStyle.dp(context, value)
}
