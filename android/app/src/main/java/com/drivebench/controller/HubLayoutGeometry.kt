package com.drivebench.controller

/** Content constraints only. Outer sheet geometry is deliberately unchanged. All dimensions are px. */
internal object HubLayoutGeometry {
    data class Stack(val primaryHeight:Int,val supportTop:Int,val dividerTop:Int,val dividerHeight:Int)
    fun stack(height:Int,supportHeight:Int,density:Float,separated:Boolean):Stack {
        val available=height.coerceAtLeast(0)
        val support=supportHeight.coerceIn(0,available)
        val line=if(separated)minOf(density.toInt().coerceAtLeast(1),available-support)else 0
        val count=if(separated)2 else 1
        val gap=minOf(((if(separated)HubV2Style.GUTTER else HubV2Style.GAP)*density).toInt(),(available-support-line)/count)
        val primary=available-support-line-count*gap
        return Stack(primary,available-support,primary+gap,line)
    }
    data class Columns(val sideBySide:Boolean,val primary:Int,val rail:Int,val gap:Int,val divider:Int)
    fun columns(width:Int,density:Float,fontScale:Float):Columns {
        val available=width.coerceAtLeast(1)
        val side=HubSheetPresentation.sideActions(available/density,fontScale)
        if(!side)return Columns(false,available,available,0,0)
        val gap=(HubV2Style.GUTTER*density).toInt()
        val divider=(density).toInt().coerceAtLeast(1)
        val rail=minOf(available/3,(208*density*fontScale.coerceIn(1f,1.5f)).toInt())
        return Columns(true,(available-rail-2*gap-divider).coerceAtLeast(1),rail,gap,divider)
    }
    data class Actions(val horizontal:Boolean,val paste:Int,val scan:Int,val gap:Int)
    fun actions(width:Int,density:Float,fontScale:Float):Actions {
        val available=width.coerceAtLeast(1)
        val scale=fontScale.coerceAtLeast(1f)
        val gap=(HubV2Style.GUTTER*density).toInt()
        val scan=(192*density*scale).toInt().coerceAtLeast(1)
        val paste=(280*density*scale).toInt().coerceAtLeast(1)
        val horizontal=available>=paste+scan+gap
        return if(horizontal) Actions(true,paste,scan,gap)
        else Actions(false,minOf(available,(320*density*scale).toInt()),minOf(available,scan),gap)
    }
}
