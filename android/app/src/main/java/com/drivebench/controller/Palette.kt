package com.drivebench.controller

import android.graphics.Color
import android.graphics.Typeface
import android.os.Build

/** Shared native UI tokens. No theme state or per-frame lookups. */
internal object Palette {
    val rail = 0xFF10161F.toInt()
    val panel = 0xFF151B24.toInt()
    val surface = 0xFF202933.toInt()
    val quietSurface = 0xFF1B232D.toInt()
    val line = 0xFF303D49.toInt()
    val groupLine = 0xFF364451.toInt()
    val inset = 0xFF151E27.toInt()
    val track = 0xFF647585.toInt()
    val text = 0xFFEFF4F8.toInt()
    val muted = 0xFFABB9C6.toInt()
    val accent = 0xFF6CDEC9.toInt()
    val amber = 0xFFDEB481.toInt()
    val selected = 0xFF1B3739.toInt()
    val selectedEdge = 0xFF4A8179.toInt()
    val disabled = 0xFF95A3AF.toInt()
    val hubSurface = Color.rgb(25,31,40)
    val hubMenu = Color.rgb(37,45,56)
    val hubText = Color.rgb(241,244,247)
    val hubMuted = Color.rgb(169,182,196)
    val hubAccent = Color.rgb(115,219,199)
    val hubAvailabilityGreen = Color.rgb(157,218,190)
    val hubAccentInk = Color.rgb(17,40,35)
    val hubLine = Color.rgb(43,51,62)
    val hubDanger = Color.rgb(233,180,173)
    val asphalt = Color.rgb(16,25,34)
    val pad = Color.rgb(25,39,51)
    val padEdge = Color.rgb(49,70,84)
    val steering = Color.rgb(124,189,250)
    val steeringTrack = Color.rgb(58,82,102)
    val brake = Color.rgb(244,145,145)
    val throttle = Color.rgb(118,225,195)
    val practice = Color.rgb(181,198,212)
    val hud = Color.rgb(239,246,252)
    val warning = Color.rgb(243,196,128)
    val healthyFill = Color.rgb(23,41,39)
    val healthyBorder = Color.rgb(54,80,73)
    val warnFill = Color.rgb(45,39,32)
    val warnBorder = Color.rgb(98,81,60)
    val pending = Color.rgb(189,204,215)
    val pendingFill = Color.rgb(25,38,47)
    val pendingBorder = Color.rgb(57,73,86)
    val header = 0xFF192128.toInt()
    val headerBorder = 0xFF33434F.toInt()
    val scrim = 0xAA000000.toInt()
    val ripple = 0x246CDEC9
    val headerRipple = 0x24FFFFFF
    val hubRipple = 0x245DDDC5
    val inkRipple = 0x22000000
    val experimental = 0xFF66533D.toInt()
    val hubActive = Color.rgb(34,45,53)
    val hubRow = Color.rgb(28,36,46)
    val hubDisabled = Color.rgb(126,140,155)
    val accentInk = hubAccentInk
    val regular = Typeface.create("sans-serif-condensed", Typeface.NORMAL)
    val medium = if (Build.VERSION.SDK_INT >= 28) Typeface.create(regular, 500, false)
        else Typeface.create("sans-serif-condensed-medium", Typeface.NORMAL)
    val semibold = if (Build.VERSION.SDK_INT >= 28) Typeface.create(regular, 600, false) else medium
}
