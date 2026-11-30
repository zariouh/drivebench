package com.drivebench.controller

/** Android-independent event routing; the view supplies pointer IDs and dp coordinates. */
enum class TouchAction { DOWN, POINTER_DOWN, MOVE, POINTER_UP, UP, CANCEL, OUTSIDE }
data class TouchPointer(val id: Int, val x: Float, val y: Float)

class TouchInputDispatcher(private val engine: ControlEngine, private val roleAt: (Float, Float) -> Role?) {
    private var awaitingDown = false

    internal fun clearForSuspension() {
        engine.releaseAll("interactive input suspended")
        awaitingDown = true
    }

    /** Returns true only when a new pointer actually acquires an unoccupied role.
     * Rejected/stale position samples never suppress authoritative releases.
     */
    fun dispatch(action: TouchAction, actionIndex: Int, pointers: List<TouchPointer>, positionsAreFresh: Boolean = true): Boolean {
        if (action == TouchAction.CANCEL || action == TouchAction.OUTSIDE) {
            engine.releaseAll(if (action == TouchAction.CANCEL) "Android ACTION_CANCEL" else "Android ACTION_OUTSIDE")
            return false
        }
        if (awaitingDown) {
            if (action != TouchAction.DOWN || !positionsAreFresh) return false
            awaitingDown = false
        }
        // DOWN starts a new Android stream, not an additional thumb. Remove any orphan
        // left by a missing terminal event before admitting or rejecting the new sample.
        if (action == TouchAction.DOWN) engine.releaseAll("Android ACTION_DOWN stream boundary")
        val changed = pointers.getOrNull(actionIndex)
        if (action != TouchAction.MOVE && changed == null) {
            engine.releaseAll("invalid touch transition")
            return false
        }
        if (action == TouchAction.UP) {
            engine.up(changed!!.id)
            engine.releaseAll("Android ACTION_UP ended stream")
            return false
        }
        if (action == TouchAction.POINTER_UP) engine.up(changed!!.id)
        if (!positionsAreFresh) return false

        // Every positional event also carries the other fingers' latest positions.
        // Resolve by ID afresh: array indices can change whenever another finger lifts.
        engine.contacts.forEach { owned ->
            val point = pointers.firstOrNull { it.id == owned.id }
            if (point == null) engine.up(owned.id)
            else engine.move(owned.id, point.x, point.y)
        }
        if (action == TouchAction.DOWN || action == TouchAction.POINTER_DOWN) {
            val point = changed!!
            val role = roleAt(point.x, point.y) ?: return false
            return engine.down(point.id, role, point.x, point.y)
        }
        return false
    }
}
