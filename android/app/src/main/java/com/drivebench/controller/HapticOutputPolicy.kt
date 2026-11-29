package com.drivebench.controller

data class HapticSystemState(val master: Int=1,val touchEnabled: Int=1,val touchIntensity: Int=-1,
    val hardwareIntensity: Int=-1,val mediaIntensity: Int=-1)
enum class HapticOutputRoute(val label: String) {
    TOUCH("System touch"), PHYSICAL_DETENT("Physical detent"), LEGACY_GAME("Legacy game")
}
object HapticOutputPolicy {
    fun select(sdk: Int,state: HapticSystemState): HapticOutputRoute =
        if(state.touchEnabled!=0 && state.touchIntensity!=0) HapticOutputRoute.TOUCH
        else if(sdk>=33) HapticOutputRoute.PHYSICAL_DETENT else HapticOutputRoute.LEGACY_GAME
}
data class HapticRequestResult(val route: HapticOutputRoute,val returned: Boolean,val stale: Boolean=false,val error: String="")

/** Vibration APIs return no playback acknowledgement. Never call a returned request 'played'. */
class HapticOutputDispatcher(private val send: (HapticOutputRoute) -> Unit) {
    fun request(sdk: Int,state: HapticSystemState,current: () -> Boolean): HapticRequestResult {
        val route=HapticOutputPolicy.select(sdk,state)
        if(!current()) return HapticRequestResult(route,false,stale=true)
        return try { send(route);HapticRequestResult(route,true) }
        catch(error: RuntimeException) { HapticRequestResult(route,false,error=error.javaClass.simpleName) }
    }
}
