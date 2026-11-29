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
    private var horizontal:Boolean?=null
    override fun onMeasure(widthMeasureSpec:Int,heightMeasureSpec:Int){
        val side=MeasureSpec.getSize(widthMeasureSpec)/resources.displayMetrics.density>=480*resources.configuration.fontScale
        if(horizontal!=side){
            horizontal=side;orientation=if(side)HORIZONTAL else VERTICAL
            for(i in 0 until childCount)getChildAt(i).layoutParams=LayoutParams(if(side)0 else -1,-2,if(side)1f else 0f)
        }
        super.onMeasure(widthMeasureSpec,heightMeasureSpec)
    }
}

/** Fixed lower actions at ordinary size; both regions remain scrollable under accessibility constraints. */
@SuppressLint("ViewConstructor")
internal class HubPairingWorkspace(context:Context,steps:View,actions:View):ViewGroup(context) {
    private val instructions=ScrollView(context).apply{addView(steps);isVerticalScrollBarEnabled=false}
    private val controls=ScrollView(context).apply{addView(actions);isVerticalScrollBarEnabled=false}
    private var stacked=HubLayoutGeometry.stack(0,0,resources.displayMetrics.density,false)
    init{addView(instructions,LayoutParams(-1,-1));addView(controls,LayoutParams(-1,-2))}
    override fun onMeasure(widthMeasureSpec:Int,heightMeasureSpec:Int){
        val w=MeasureSpec.getSize(widthMeasureSpec);val h=MeasureSpec.getSize(heightMeasureSpec)
        controls.measure(exact(w),MeasureSpec.makeMeasureSpec(h/2,MeasureSpec.AT_MOST))
        stacked=HubLayoutGeometry.stack(h,controls.measuredHeight,resources.displayMetrics.density,false)
        instructions.measure(exact(w),exact(stacked.primaryHeight))
        setMeasuredDimension(w,h)
    }
    override fun onLayout(changed:Boolean,l:Int,t:Int,r:Int,b:Int){
        instructions.layout(0,0,width,instructions.measuredHeight)
        controls.layout(0,stacked.supportTop,width,height)
    }
    private fun exact(n:Int)=MeasureSpec.makeMeasureSpec(n,MeasureSpec.EXACTLY)
}

/** A real icon/text group, centered by Android layout gravity, not compound-drawable padding. */
@SuppressLint("ViewConstructor")
internal class HubActionButton(context:Context,title:String,kind:String,primary:Boolean,action:()->Unit):FrameLayout(context) {
    init {
        val foreground=if(primary)HubV2Style.accentInk else HubV2Style.text
        val disabled=intArrayOf(-android.R.attr.state_enabled)
        val colors=ColorStateList(
            arrayOf(disabled,intArrayOf()),
            intArrayOf(if(primary)HubV2Style.muted else android.graphics.Color.rgb(126,140,155),foreground)
        )
        minimumHeight=HubV2Style.dp(context,HubV2Style.TOUCH_TARGET)
        minimumWidth=minimumHeight
        setPadding(HubV2Style.dp(context,14),HubV2Style.dp(context,8),HubV2Style.dp(context,14),HubV2Style.dp(context,8))
        background=if(primary) StateListDrawable().apply {
            addState(disabled,HubV2Style.shape(context,HubV2Style.line,9))
            addState(intArrayOf(),android.graphics.drawable.RippleDrawable(ColorStateList.valueOf(0x22000000),HubV2Style.shape(context,HubV2Style.accent,9),null))
        } else HubV2Style.feedback(context)
        val group=LinearLayout(context).apply{gravity=Gravity.CENTER;isDuplicateParentStateEnabled=true;importantForAccessibility=IMPORTANT_FOR_ACCESSIBILITY_NO_HIDE_DESCENDANTS}
        val icon=ImageView(context).apply {
            isDuplicateParentStateEnabled=true
            setImageDrawable(HubV2Style.Glyph(context,kind))
            if(primary)imageTintList=colors
        }
        val label=HubV2Style.label(context,title,15f,if(primary)600 else 500,foreground).apply{gravity=Gravity.CENTER;setTextColor(colors);isDuplicateParentStateEnabled=true}
        group.addView(icon,LinearLayout.LayoutParams(HubV2Style.dp(context,24),HubV2Style.dp(context,24)).apply{marginEnd=HubV2Style.dp(context,HubV2Style.GAP)})
        group.addView(label,LinearLayout.LayoutParams(-2,-2))
        addView(group,LayoutParams(-2,-2,Gravity.CENTER))
        contentDescription=title;isFocusable=true;setOnClickListener{action()}
    }
    override fun onInitializeAccessibilityNodeInfo(info:AccessibilityNodeInfo){super.onInitializeAccessibilityNodeInfo(info);info.className=Button::class.java.name}
}

/** Bounded action widths; never split the entire sheet into two stretched buttons. */
@SuppressLint("ViewConstructor")
internal class HubPairingActions(context:Context,private val paste:View,private val scan:View):ViewGroup(context) {
    private var sizes=HubLayoutGeometry.actions(1,resources.displayMetrics.density,resources.configuration.fontScale)
    init{addView(paste,LayoutParams(-2,-2));addView(scan,LayoutParams(-2,-2))}
    override fun onMeasure(widthMeasureSpec:Int,heightMeasureSpec:Int){
        val w=MeasureSpec.getSize(widthMeasureSpec)
        sizes=HubLayoutGeometry.actions(w,resources.displayMetrics.density,resources.configuration.fontScale)
        paste.measure(exact(sizes.paste),MeasureSpec.makeMeasureSpec(0,MeasureSpec.UNSPECIFIED))
        scan.measure(exact(sizes.scan),MeasureSpec.makeMeasureSpec(0,MeasureSpec.UNSPECIFIED))
        val h=if(sizes.horizontal)maxOf(paste.measuredHeight,scan.measuredHeight)else paste.measuredHeight+scan.measuredHeight+sizes.gap
        setMeasuredDimension(w,h)
    }
    override fun onLayout(changed:Boolean,l:Int,t:Int,r:Int,b:Int){
        if(sizes.horizontal){
            val start=(width-sizes.paste-sizes.scan-sizes.gap)/2
            paste.layout(start,(height-paste.measuredHeight)/2,start+sizes.paste,(height+paste.measuredHeight)/2)
            val x=start+sizes.paste+sizes.gap
            scan.layout(x,(height-scan.measuredHeight)/2,x+sizes.scan,(height+scan.measuredHeight)/2)
        }else{
            paste.layout((width-sizes.paste)/2,0,(width+sizes.paste)/2,paste.measuredHeight)
            scan.layout((width-sizes.scan)/2,paste.measuredHeight+sizes.gap,(width+sizes.scan)/2,height)
        }
    }
    private fun exact(n:Int)=MeasureSpec.makeMeasureSpec(n,MeasureSpec.EXACTLY)
}
