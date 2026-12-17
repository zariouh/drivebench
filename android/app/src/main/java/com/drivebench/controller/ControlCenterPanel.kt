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

    private val workspace = LinearLayout(context).apply {
        background = ControlCenterStyle.shape(context, ControlCenterStyle.panel,
            ControlCenterStyle.WORKSPACE_RADIUS, ControlCenterStyle.line)
        clipToOutline = true
    }
    private lateinit var title: TextView
    private lateinit var closeSettings: View
    private val navigation = LinearLayout(context)
    private lateinit var rail: LinearLayout
    private lateinit var railScroll: ScrollView
    private lateinit var compactScroll: HorizontalScrollView
    private lateinit var navigationFrame: FrameLayout
    private val pages = FrameLayout(context)
    private val detail = LinearLayout(context)

    private fun prepareHeader() = detail.apply {
        title = ControlCenterStyle.heading(context, "", ControlCenterStyle.CATEGORY_SP)
        closeSettings = ControlCenterStyle.close(context) { dismiss() }
        orientation = LinearLayout.VERTICAL
        addView(header(title, closeSettings))
        addView(ControlCenterStyle.divider(context), LinearLayout.LayoutParams(MATCH_PARENT, dp(1)))
        addView(pages, LinearLayout.LayoutParams(MATCH_PARENT, 0, 1f))
    }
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
            val icon = requireNotNull(context.getDrawable(section.icon)).mutate()
            icon.setTintList(iconColors)
            icon.setBounds(0, 0, dp(15), dp(15))
            compoundDrawablePadding = dp(8)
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
        setBackgroundColor(0x85000000.toInt())
        isClickable = true
        importantForAccessibility = IMPORTANT_FOR_ACCESSIBILITY_NO
    }

    private fun prepareNavigation() {
        rail = LinearLayout(context).apply {
            orientation = LinearLayout.VERTICAL
            setPadding(dp(6), dp(6), dp(6), dp(6))
            addView(ControlCenterStyle.heading(context, context.getString(R.string.control_center), ControlCenterStyle.SUPPORT_SP).apply {
                setTextColor(ControlCenterStyle.muted)
                setPaddingRelative(dp(8), dp(8), dp(8), dp(5))
            })
        }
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
            workspace.layoutParams.width = dp(next.panelDp)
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
                val label = context.getString(if (wide) sections[i].title else sections[i].compactTitle)
                if (button.text != label) button.text = label
                button.layoutParams = LinearLayout.LayoutParams(if (wide) MATCH_PARENT else WRAP_CONTENT, WRAP_CONTENT).apply {
                    if (!wide && i != 0) marginStart = dp(2)
                }
            }
        }
        super.onMeasure(widthMeasureSpec, heightMeasureSpec)
    }

    private fun createPage(index: Int): Iterator<Unit> {
        val content = LinearLayout(context).apply {
            orientation = LinearLayout.VERTICAL
            setPadding(dp(14), dp(ControlCenterStyle.GROUP_GAP), dp(14), dp(12))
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
                ControlCenterStyle.WORKSPACE_RADIUS, ControlCenterStyle.line)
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
        addView(details, LayoutParams(workspace.layoutParams.width, MATCH_PARENT, Gravity.END))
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
        setPadding(dp(14), dp(3), dp(4), dp(3))
        addView(heading, LinearLayout.LayoutParams(0, WRAP_CONTENT, 1f).apply { marginEnd = dp(8) })
        actions.forEachIndexed { index, action ->
            addView(action, LinearLayout.LayoutParams(WRAP_CONTENT, WRAP_CONTENT).apply {
                if (index != 0) marginStart = dp(4)
            })
        }
    }

    private fun dp(value: Int) = ControlCenterStyle.dp(context, value)
}
