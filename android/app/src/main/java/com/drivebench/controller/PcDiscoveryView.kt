package com.drivebench.controller

import android.content.Context
import android.widget.LinearLayout

// Created programmatically with its lifecycle-scoped link; never inflated from XML.
@android.annotation.SuppressLint("ViewConstructor")
internal class PcDiscoveryView(context: Context, private val link: PhoneLink,
    private val selected: (DiscoveredPc) -> Unit) : LinearLayout(context) {
    private val status = ControlCenterStyle.note(context, "")
    private val rows = LinearLayout(context).apply { orientation = VERTICAL }
    private var entries = emptyList<DiscoveredPc>()
    private val buttons = mutableMapOf<String, android.widget.LinearLayout>()
    private var running = false
    private var aggregatedVisible = true
    var available = true
        set(value) { field = value; updateLifecycle() }
    private val discovery: Lazy<LocalPcDiscovery> = lazy(LazyThreadSafetyMode.NONE) {
        LocalPcDiscovery(context, { link.trustedPins }) { pcs, message ->
            val found = pcs.map { it.identity }.toSet()
            val trusted = link.trustedPins
            entries = pcs.filter { it.identity in trusted } + link.savedWifiEndpoints.filter { it.identity !in found } +
                pcs.filter { it.identity !in trusted }
            status.text = if (pcs.isEmpty()) "$message\nSaved Wi-Fi addresses remain available. Pair new PC to add another." else message
            val ids = entries.map { it.identity }.toSet()
            buttons.keys.filter { it !in ids }.toList().forEach { id -> rows.removeView(buttons.remove(id)) }
            rows.removeAllViews()
            var previousGroup = ""
            entries.forEach { pc ->
                val saved = pc.identity in trusted
                val group = when { !saved -> "Unpaired PCs"; pc.identity in found -> "Discovered on Wi-Fi"; else -> "Saved PCs · not currently discovered" }
                if (group != previousGroup) {
                    rows.addView(ControlCenterStyle.note(context, group)); previousGroup = group
                }
                val row = buttons.getOrPut(pc.identity) {
                    LinearLayout(context).apply {
                        orientation = HORIZONTAL
                        addView(ControlCenterStyle.button(context, "") {
                            val current = entries.firstOrNull { it.identity == pc.identity }
                            if (available && current != null && current.identity in link.trustedPins && current.compatible) selected(current)
                        }, LayoutParams(0, -2, 1f))
                        addView(ControlCenterStyle.button(context, "Forget") {
                            if (available && link.view.offlinePractice) android.app.AlertDialog.Builder(context)
                                .setTitle("Forget this PC?").setMessage("Remove its saved credential from this phone. A new QR scan will be required. This does not revoke the phone on Windows.")
                                .setNegativeButton("Cancel", null).setPositiveButton("Forget") { _, _ ->
                                    try {
                                        link.forgetPc(pc.identity)
                                        discovery.value.stop(); running = false; updateLifecycle()
                                    } catch (_: Exception) { status.text = context.getString(R.string.trust_change_failed) }
                                }.show()
                        })
                    }
                }
                val connect = row.getChildAt(0) as android.widget.Button
                val action = when {
                    !pc.compatible -> "Update required"
                    saved -> "Reconnect securely"
                    else -> "Pair new PC using QR"
                }
                connect.text = context.getString(R.string.pc_connection_row, pc.name, pc.identity.take(8), pc.host, pc.port, action)
                connect.isEnabled = saved && pc.compatible
                row.getChildAt(1).visibility = if (saved) VISIBLE else GONE
                rows.addView(row, LayoutParams(-1, -2))
            }
        }
    }
    init { orientation = VERTICAL; addView(status); addView(rows) }
    override fun onVisibilityAggregated(isVisible: Boolean) {
        super.onVisibilityAggregated(isVisible); aggregatedVisible = isVisible; updateLifecycle()
    }
    override fun onAttachedToWindow() { super.onAttachedToWindow(); updateLifecycle() }
    override fun onDetachedFromWindow() { if (discovery.isInitialized()) discovery.value.stop(); running = false; super.onDetachedFromWindow() }
    private fun updateLifecycle() {
        val visible = available && aggregatedVisible && isAttachedToWindow && isShown && windowVisibility == VISIBLE
        if (visible && !running) {
            running = true
            try { discovery.value.start() }
            catch (_: Exception) { status.text = context.getString(R.string.discovery_unavailable_manual) }
        } else if (!visible && running) {
            if (discovery.isInitialized()) discovery.value.stop()
            running = false; entries = emptyList(); rows.removeAllViews(); buttons.clear()
        }
    }
}
