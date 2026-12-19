package com.drivebench.controller

import android.annotation.SuppressLint
import android.content.Context
import android.content.res.ColorStateList
import android.graphics.drawable.StateListDrawable
import android.view.Gravity
import android.view.View
import android.view.ViewGroup
import android.view.accessibility.AccessibilityNodeInfo
import android.widget.*

/** Both scroll viewports are constrained to the space remaining below the shared header. */
@SuppressLint("ViewConstructor")
internal class HubWorkspace(context:Context,private val primary:View,private val rail:View):ViewGroup(context) {
    private val divider=View(context).apply { setBackgroundColor(HubV2Style.line);importantForAccessibility=IMPORTANT_FOR_ACCESSIBILITY_NO }
    private var columns=HubLayoutGeometry.columns(1,resources.displayMetrics.density,resources.configuration.fontScale)
    private var stacked=HubLayoutGeometry.stack(0,0,resources.displayMetrics.density,true)
    init { addView(primary,LayoutParams(-1,-1));addView(divider,LayoutParams(1,-1));addView(rail,LayoutParams(-1,-1)) }
    override fun onMeasure(widthMeasureSpec:Int,heightMeasureSpec:Int){
        val w=MeasureSpec.getSize(widthMeasureSpec);val h=MeasureSpec.getSize(heightMeasureSpec)
        columns=HubLayoutGeometry.columns(w,resources.displayMetrics.density,resources.configuration.fontScale)
        val c=columns
        if(c.sideBySide){
            primary.measure(exact(c.primary),exact(h));rail.measure(exact(c.rail),exact(h))
            divider.measure(exact(c.divider),exact(h))
        }else{
            rail.measure(exact(w),MeasureSpec.makeMeasureSpec(h/2,MeasureSpec.AT_MOST))
            stacked=HubLayoutGeometry.stack(h,rail.measuredHeight,resources.displayMetrics.density,true)
            primary.measure(exact(w),exact(stacked.primaryHeight))
            divider.measure(exact(w),exact(stacked.dividerHeight))
        }
        setMeasuredDimension(w,h)
    }
    override fun onLayout(changed:Boolean,l:Int,t:Int,r:Int,b:Int){
        val c=columns
        if(c.sideBySide){
            primary.layout(0,0,c.primary,height)
            val x=c.primary+c.gap
            divider.layout(x,0,x+c.divider,height)
            rail.layout(x+c.divider+c.gap,0,width,height)
        }else{
            primary.layout(0,0,width,primary.measuredHeight)
            val y=stacked.dividerTop
            divider.layout(0,y,width,y+divider.measuredHeight)
            rail.layout(0,stacked.supportTop,width,height)
        }
    }
    private fun exact(n:Int)=MeasureSpec.makeMeasureSpec(n.coerceAtLeast(0),MeasureSpec.EXACTLY)
}

/** Equal instruction columns with a vertical fallback at narrow widths or larger font scales. */
@SuppressLint("ViewConstructor")
internal class HubPairingSteps(context:Context):LinearLayout(context) {
    init { gravity = Gravity.CENTER_VERTICAL }
    private var horizontal:Boolean?=null
    override fun onMeasure(widthMeasureSpec:Int,heightMeasureSpec:Int){
        val side=HubLayoutGeometry.pairSideBySide(MeasureSpec.getSize(widthMeasureSpec), resources.displayMetrics.density, resources.configuration.fontScale)
        if(horizontal!=side){
            horizontal=side;orientation=if(side)HORIZONTAL else VERTICAL
            for(i in 0 until childCount)getChildAt(i).layoutParams=LayoutParams(if(side)0 else -1,-2,if(side)1f else 0f)
        }
        super.onMeasure(widthMeasureSpec,heightMeasureSpec)
    }
}

/** A real icon/text group, centered by Android layout gravity, not compound-drawable padding. */
@SuppressLint("ViewConstructor")
internal class HubActionButton(context:Context,title:String,kind:String,primary:Boolean,action:()->Unit):FrameLayout(context) {
    init {
        val foreground=if(primary)HubV2Style.accentInk else HubV2Style.text
        val disabled=intArrayOf(-android.R.attr.state_enabled)
        val colors=ColorStateList(
            arrayOf(disabled,intArrayOf()),
            intArrayOf(if(primary)HubV2Style.muted else Palette.hubDisabled,foreground)
        )
        minimumHeight=HubV2Style.dp(context,HubV2Style.TOUCH_TARGET)
        minimumWidth=minimumHeight
        setPadding(HubV2Style.dp(context,14),HubV2Style.dp(context,8),HubV2Style.dp(context,14),HubV2Style.dp(context,8))
        background=if(primary) StateListDrawable().apply {
            addState(disabled,HubV2Style.shape(context,HubV2Style.line,9))
            addState(intArrayOf(),android.graphics.drawable.RippleDrawable(ColorStateList.valueOf(Palette.inkRipple),HubV2Style.shape(context,HubV2Style.accent,9),null))
        } else android.graphics.drawable.RippleDrawable(ColorStateList.valueOf(Palette.ripple), HubV2Style.shape(context, HubV2Style.menu, 10, true), null)
        val group=LinearLayout(context).apply{gravity=Gravity.CENTER;isDuplicateParentStateEnabled=true;importantForAccessibility=IMPORTANT_FOR_ACCESSIBILITY_NO_HIDE_DESCENDANTS}
        val icon=ImageView(context).apply {
            isDuplicateParentStateEnabled=true
            setImageDrawable(HubV2Style.Glyph(context,kind))
            if(primary)imageTintList=colors
        }
        val label=HubV2Style.label(context,title,14f,600,foreground).apply{gravity=Gravity.CENTER;setTextColor(colors);isDuplicateParentStateEnabled=true}
        group.addView(icon,LinearLayout.LayoutParams(HubV2Style.dp(context,18),HubV2Style.dp(context,18)).apply{marginEnd=HubV2Style.dp(context,HubV2Style.GAP)})
        group.addView(label,LinearLayout.LayoutParams(-2,-2))
        addView(group,LayoutParams(-2,-2,Gravity.CENTER))
        contentDescription=title;isFocusable=true;setOnClickListener{action()}
    }
    override fun onInitializeAccessibilityNodeInfo(info:AccessibilityNodeInfo){super.onInitializeAccessibilityNodeInfo(info);info.className=Button::class.java.name}
}
