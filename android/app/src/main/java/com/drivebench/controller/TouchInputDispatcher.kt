package com.drivebench.controller

/** Android-independent event routing; the view supplies pointer IDs and dp coordinates. */
enum class TouchAction { DOWN, POINTER_DOWN, MOVE, POINTER_UP, UP, CANCEL, OUTSIDE }
data class TouchPointer(val id: Int, val x: Float, val y: Float)

internal interface TouchPointers {
    val count: Int
    fun id(index: Int): Int
    fun x(index: Int): Float
    fun y(index: Int): Float
}

class TouchInputDispatcher(private val engine: ControlEngine, private val roleAt: (Float, Float) -> Role?) {
    internal var awaitingDown = false
        private set

    internal fun clearForSuspension() {
        engine.releaseAll("interactive input suspended")
        awaitingDown = true
    }

    /** Returns true only when a new pointer actually acquires an unoccupied role.
     * Rejected/stale position samples never suppress authoritative releases.
     */
    fun dispatch(action: TouchAction, actionIndex: Int, pointers: List<TouchPointer>, positionsAreFresh: Boolean = true): Boolean =
        dispatch(action, actionIndex, object : TouchPointers {
            override val count get() = pointers.size
            override fun id(index: Int) = pointers[index].id
            override fun x(index: Int) = pointers[index].x
            override fun y(index: Int) = pointers[index].y
        }, positionsAreFresh)

    internal fun dispatch(action: TouchAction, actionIndex: Int, pointers: TouchPointers, positionsAreFresh: Boolean): Boolean {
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
        if (action != TouchAction.MOVE && actionIndex !in 0 until pointers.count) {
            engine.releaseAll("invalid touch transition")
            return false
        }
        if (action == TouchAction.UP) {
            engine.up(pointers.id(actionIndex))
            engine.releaseAll("Android ACTION_UP ended stream")
            return false
        }
        if (action == TouchAction.POINTER_UP) engine.up(pointers.id(actionIndex))
        if (!positionsAreFresh) return false

        // Every positional event also carries the other fingers' latest positions.
        // Resolve by ID afresh: array indices can change whenever another finger lifts.
        var contact = 0
        while (contact < engine.contactCount) {
            val id = engine.contactAt(contact).id
            var pointer = 0
            while (pointer < pointers.count && pointers.id(pointer) != id) pointer++
            if (pointer == pointers.count) engine.releaseAt(contact)
            else if (engine.moveAt(contact, pointers.x(pointer), pointers.y(pointer))) contact++
        }
        if (action == TouchAction.DOWN || action == TouchAction.POINTER_DOWN) {
            val x = pointers.x(actionIndex)
            val y = pointers.y(actionIndex)
            val role = roleAt(x, y) ?: return false
            return engine.down(pointers.id(actionIndex), role, x, y)
        }
        return false
    }
}
