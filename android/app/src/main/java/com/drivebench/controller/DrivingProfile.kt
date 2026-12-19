package com.drivebench.controller

import android.content.Context
import android.content.SharedPreferences
import android.view.Gravity
import android.widget.ImageView
import android.widget.LinearLayout
import android.widget.LinearLayout.LayoutParams
import android.widget.TextView

internal enum class DrivingProfile(val id: String, val title: Int, val detail: Int, val icon: Int) {
    STANDARD("standard", R.string.profile_standard, R.string.profile_standard_detail, R.drawable.ic_drive_gamepad),
    TRUCK("truck", R.string.profile_truck, R.string.profile_truck_detail, R.drawable.ic_drive_truck);

    fun save(prefs: SharedPreferences) = prefs.edit().putString(KEY, id).apply()

    companion object {
        private const val KEY = "driving_profile"
        fun load(prefs: SharedPreferences) = if (prefs.getString(KEY, null) == TRUCK.id) TRUCK else STANDARD
    }
}

internal fun ControlCenterGroup.addProfiles(initial: DrivingProfile, select: (DrivingProfile) -> Unit) {
    val style = ControlCenterStyle
    fun dp(value: Int) = style.dp(context, value)
    addView(style.note(context, context.getString(R.string.profiles_intro)))
    val cards = DrivingProfile.entries.map { ProfileCard(context, it) }
    for (card in cards) {
        card.mark(card.profile == initial)
        card.setOnClickListener {
            if (!card.isSelected) {
                select(card.profile)
                cards.forEach { it.mark(it === card) }
            }
        }
        addView(card, LayoutParams(-1, -2).apply { setMargins(0, dp(4), 0, dp(4)) })
    }
    addView(style.note(context, context.getString(R.string.profiles_note)))
}

private class ProfileCard(context: Context, val profile: DrivingProfile) : LinearLayout(context) {
    private fun dp(value: Int) = ControlCenterStyle.dp(context, value)
    private val icon = ImageView(context)
    private val title = ControlCenterStyle.heading(context, context.getString(profile.title), 16f)
    private val check = ImageView(context)

    init {
        gravity = Gravity.CENTER_VERTICAL
        minimumHeight = dp(66)
        isFocusable = true
        contentDescription = "${title.text}. ${context.getString(profile.detail)}"
        setPadding(dp(12), dp(10), dp(12), dp(10))
        icon.setImageResource(profile.icon)
        addView(icon, LayoutParams(dp(27), dp(27)))
        addView(LinearLayout(context).apply {
            orientation = VERTICAL
            addView(title)
            addView(TextView(context).apply {
                setText(profile.detail)
                typeface = Palette.regular
                textSize = 13f
                setTextColor(ControlCenterStyle.muted)
                setPadding(0, dp(4), 0, 0)
            })
        }, LayoutParams(0, -2, 1f).apply { setMargins(dp(12), 0, dp(12), 0) })
        check.setColorFilter(Palette.accentInk)
        check.setPadding(dp(2), dp(2), dp(2), dp(2))
        addView(check, LayoutParams(dp(19), dp(19)))
    }

    fun mark(chosen: Boolean) {
        val style = ControlCenterStyle
        isSelected = chosen
        background = style.shape(context, if (chosen) style.selected else style.inset, 10,
            if (chosen) style.accent else style.groupLine)
        val tint = if (chosen) style.accent else style.text
        title.setTextColor(tint)
        icon.setColorFilter(tint)
        check.background = style.shape(context, if (chosen) style.accent else 0, 10,
            if (chosen) style.accent else style.track)
        check.setImageResource(if (chosen) R.drawable.ic_drive_check else 0)
    }
}
