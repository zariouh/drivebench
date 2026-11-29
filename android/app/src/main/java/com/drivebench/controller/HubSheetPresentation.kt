package com.drivebench.controller

/** Presentation of adapter observations, not a radio-state probe or an authentication decision. */
internal object HubSheetPresentation {
    fun heightBudget(available:Int,preferredReveal:Int)= (available-minOf(preferredReveal,available/4)).coerceAtLeast(1)
    fun sideActions(widthDp:Float,fontScale:Float)=widthDp>=600*fontScale.coerceAtLeast(1f)
    fun discovery(message:String,seen:Int):String=when {
        seen>0 -> "Local discovery active"
        message.startsWith("Connect to Wi-Fi") -> "Wi-Fi not visible to discovery · saved addresses kept"
        message.startsWith("Looking") -> "Searching for computers…"
        message.contains("unavailable",true)||message.contains("restricted",true)->"Discovery unavailable · try saved address"
        else -> "Not discovered · saved address still works"
    }
}
