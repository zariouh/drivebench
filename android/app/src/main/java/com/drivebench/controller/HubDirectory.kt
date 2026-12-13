package com.drivebench.controller

/** Presentation only. Discovery never supplies a credential or changes a saved identity. */
internal object HubDirectory {
    fun computers(saved: List<DiscoveredPc>, found: List<DiscoveredPc>): List<DiscoveredPc> =
        saved.map { pc -> found.firstOrNull { it.identity == pc.identity } ?: pc }
    // The Receiver listens on one selected transport. A scoped USB proof is stronger than an announcement.
    fun preferredRoute(pin: String, usb: ReconnectRoute?, wifi: List<DiscoveredPc>): ReconnectRoute? =
        usb?.takeIf { it.pin == pin && it.binding is ReconnectBinding.Usb }
            ?: wifi.firstOrNull { it.identity == pin && it.compatible }?.wifiRoute()

    enum class Status(val label: String) {
        AVAILABLE("Available"), UNKNOWN("Status unknown"), CHECKING("Checking…"),
        CONNECTED("Connected"), FAILED("Connection failed"), INCOMPATIBLE("Receiver update required")
    }

    fun status(view: LinkView, selected: Boolean, authenticated: Boolean,
               advertised: Boolean, checkingDiscovery: Boolean, compatible: Boolean = true): Status = when {
        view.connected && authenticated -> Status.CONNECTED
        !view.connected && !view.offlinePractice && selected -> Status.CHECKING
        selected && view.stage == LinkStage.FAILED -> Status.FAILED
        !compatible -> Status.INCOMPATIBLE
        // Available means a compatible service is currently advertised, not authenticated.
        view.offlinePractice && advertised -> Status.AVAILABLE
        view.offlinePractice && checkingDiscovery -> Status.CHECKING
        else -> Status.UNKNOWN
    }

    fun canConnect(view: LinkView, busy: Boolean, compatible: Boolean) = view.offlinePractice && !busy && compatible
    fun wide(widthDp: Int, fontScale: Float) = widthDp >= 680 && fontScale <= 1.4f
}
