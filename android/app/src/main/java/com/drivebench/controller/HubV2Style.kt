package com.drivebench.controller

import android.content.Context
import android.graphics.*
import android.graphics.drawable.*
import android.content.res.ColorStateList
import android.view.*
import android.widget.*
import androidx.core.graphics.withTranslation

internal object HubV2Style {
    const val SHEET_RADIUS=18
    const val SHEET_PADDING=16
    const val TOUCH_TARGET=48
    const val ROW_INSET=4
    const val RAIL_GAP=4
    const val GAP=8
    const val GUTTER=12
    const val STEP_ICON=32
    val surface = Color.rgb(25,31,40)
    val menu = Color.rgb(37,45,56)
    val text = Color.rgb(241,244,247)
    val muted = Color.rgb(169,182,196)
    val accent = Color.rgb(115,219,199)
    val availabilityGreen = Color.rgb(157,218,190)
    val accentInk = Color.rgb(17,40,35)
    val line = Color.rgb(43,51,62)
    val danger = Color.rgb(233,180,173)
    fun dp(c: Context, n: Int) = ControlCenterStyle.dp(c,n)
    fun shape(c: Context, color: Int, radius: Int = 12, border: Boolean = false) = GradientDrawable().apply {
        setColor(color); cornerRadius=dp(c,radius).toFloat(); if(border)setStroke(dp(c,1),line)
    }
    fun type(weight: Int): Typeface = if(android.os.Build.VERSION.SDK_INT>=28) Typeface.create(Typeface.create("sans-serif",Typeface.NORMAL),weight,false)
        else Typeface.create(if(weight>=500) "sans-serif-medium" else "sans-serif",Typeface.NORMAL)
    fun label(c: Context, value: String, size: Float=14f, weight: Int=400, color: Int=muted) = TextView(c).apply {
        text=value; textSize=size; typeface=type(weight);setTextColor(color);setLineSpacing(dp(c,2).toFloat(),1f)
    }
    fun action(c:Context,title:String,kind:String,primary:Boolean=false,onClick:()->Unit)=HubActionButton(c,title,kind,primary,onClick)
    fun pairingStep(c:Context,title:String,description:String,kind:String)=LinearLayout(c).apply{
        orientation=LinearLayout.VERTICAL;gravity=Gravity.CENTER_HORIZONTAL
        val p=dp(c,GUTTER);setPadding(p,dp(c,4),p,dp(c,4))
        val icon=ImageView(c).apply{setImageDrawable(Glyph(c,kind));importantForAccessibility=View.IMPORTANT_FOR_ACCESSIBILITY_NO}
        addView(icon,LinearLayout.LayoutParams(dp(c,STEP_ICON),dp(c,STEP_ICON)).apply{gravity=Gravity.CENTER_HORIZONTAL})
        addView(label(c,title,16f,500,text).apply{gravity=Gravity.CENTER},LinearLayout.LayoutParams(-1,-2).apply{topMargin=dp(c,GAP)})
        addView(label(c,description,14f).apply{gravity=Gravity.CENTER},LinearLayout.LayoutParams(-1,-2).apply{topMargin=dp(c,4)})
    }
    fun feedback(c:Context,selected:Boolean=false):android.graphics.drawable.Drawable = RippleDrawable(ColorStateList.valueOf(0x245DDDC5),
        shape(c,if(selected)Color.rgb(34,45,53) else Color.TRANSPARENT,10),shape(c,Color.WHITE,10))
    fun rowBackground(c:Context,selected:Boolean=false):android.graphics.drawable.Drawable =
        RippleDrawable(ColorStateList.valueOf(0x245DDDC5),shape(c,if(selected)Color.rgb(34,45,53)else Color.rgb(28,36,46),10,true),shape(c,Color.WHITE,10))
    fun button(c:Context,title:String,primary:Boolean=false,action:()->Unit)=Button(c,null,0).apply {
        text=title;textSize=14f;typeface=type(600);isAllCaps=false;minHeight=dp(c,48);minWidth=dp(c,48)
        setPadding(dp(c,14),dp(c,8),dp(c,14),dp(c,8));setTextColor(ColorStateList(arrayOf(intArrayOf(-android.R.attr.state_enabled),intArrayOf()),intArrayOf(Color.rgb(126,140,155),if(primary)Color.rgb(17,40,35) else HubV2Style.text)))
        background=if(primary)RippleDrawable(ColorStateList.valueOf(0x22000000),shape(c,accent,9),null) else feedback(c)
        setOnClickListener{action()}
    }
    fun icon(c:Context,kind:String,description:String,action:()->Unit)=ImageButton(c).apply {
        setImageDrawable(Glyph(c,kind));background=feedback(c);contentDescription=description;minimumWidth=dp(c,48);minimumHeight=dp(c,48)
        setPadding(dp(c,13),dp(c,13),dp(c,13),dp(c,13));setOnClickListener{action()}
    }
    class Glyph(c:Context,private val kind:String):Drawable(){
        private val p=Paint(Paint.ANTI_ALIAS_FLAG).apply { color=muted;strokeWidth=1.65f;style=Paint.Style.STROKE;strokeCap=Paint.Cap.ROUND;strokeJoin=Paint.Join.ROUND }
        private val path=Path()
        private var tint: ColorStateList? = null
        private val qrPath = if(kind=="qr") createQrPath() else null
        private val size=dp(c,24)
        override fun getIntrinsicWidth()=size
        override fun getIntrinsicHeight()=size
        override fun draw(canvas:Canvas){canvas.withTranslation(bounds.left.toFloat(),bounds.top.toFloat()){canvas.scale(bounds.width()/24f,bounds.height()/24f)
            when(kind){
                "pc"->{canvas.drawRoundRect(3f,4f,21f,16f,2f,2f,p);canvas.drawLine(12f,16f,12f,21f,p);canvas.drawLine(8f,21f,16f,21f,p)}
                "close"->{canvas.drawLine(6f,6f,18f,18f,p);canvas.drawLine(18f,6f,6f,18f,p)}
                "more"->{for(i in 0..2)canvas.drawCircle(12f,(5+i*7).toFloat(),.8f,p)}
                "back"->{path.reset();path.moveTo(14f,6f);path.lineTo(8f,12f);path.lineTo(14f,18f);canvas.drawPath(path,p)}
                "plus"->{canvas.drawLine(12f,5f,12f,19f,p);canvas.drawLine(5f,12f,19f,12f,p)}
                "refresh"->{canvas.drawArc(4f,4f,20f,20f,35f,300f,false,p);canvas.drawLine(20f,4f,20f,10f,p);canvas.drawLine(14f,10f,20f,10f,p)}
                "edit"->{path.reset();path.moveTo(4f,16f);path.lineTo(16f,4f);path.lineTo(20f,8f);path.lineTo(8f,20f);path.lineTo(4f,20f);path.close();canvas.drawPath(path,p)}
                "trash"->{canvas.drawLine(4f,6f,20f,6f,p);canvas.drawRect(8f,3f,16f,6f,p);path.reset();path.moveTo(6f,6f);path.lineTo(7f,21f);path.lineTo(17f,21f);path.lineTo(18f,6f);canvas.drawPath(path,p)}
                "chevron"->{path.reset();path.moveTo(9f,6f);path.lineTo(15f,12f);path.lineTo(9f,18f);canvas.drawPath(path,p)}
                "clipboard"->{canvas.drawRoundRect(7f,5f,20f,21f,1f,1f,p);canvas.drawLine(4f,17f,4f,2f,p);canvas.drawLine(4f,2f,16f,2f,p)}
                "scanner"->{
                    path.reset();path.moveTo(3f,8f);path.lineTo(3f,3f);path.lineTo(8f,3f);path.moveTo(16f,3f);path.lineTo(21f,3f);path.lineTo(21f,8f);path.moveTo(3f,16f);path.lineTo(3f,21f);path.lineTo(8f,21f);path.moveTo(16f,21f);path.lineTo(21f,21f);path.lineTo(21f,16f);canvas.drawPath(path,p)
                    canvas.drawLine(7f,12f,17f,12f,p);canvas.drawRect(8f,7f,11f,9f,p);canvas.drawRect(13f,15f,16f,17f,p)
                }
                "qr"->{p.style=Paint.Style.FILL;canvas.drawPath(checkNotNull(qrPath),p)}
                else->{canvas.drawCircle(12f,12f,9f,p);canvas.drawLine(12f,11f,12f,17f,p);canvas.drawPoint(12f,7f,p)}
            }
        } }
        // ImageView delegates imageTintList to Drawable. Custom drawing must resolve that tint itself.
        override fun setTintList(tint:ColorStateList?) {
            this.tint=tint
            onStateChange(state)
        }
        override fun isStateful() = tint?.isStateful == true
        override fun onStateChange(state:IntArray):Boolean {
            val color=tint?.getColorForState(state,muted) ?: muted
            if(p.color==color)return false
            val alpha=p.alpha
            p.color=color
            p.alpha=alpha
            invalidateSelf()
            return true
        }
        override fun setAlpha(alpha:Int){p.alpha=alpha;invalidateSelf()}
        override fun setColorFilter(filter:ColorFilter?){p.colorFilter=filter;invalidateSelf()}
        @Deprecated("Drawable compatibility") override fun getOpacity()=PixelFormat.TRANSLUCENT

        private fun createQrPath()=Path().apply {
            fillType=Path.FillType.EVEN_ODD
            fun finder(x:Float,y:Float) {
                addRect(x,y,x+7,y+7,Path.Direction.CW)
                addRect(x+1.5f,y+1.5f,x+5.5f,y+5.5f,Path.Direction.CW)
                addRect(x+2.75f,y+2.75f,x+4.25f,y+4.25f,Path.Direction.CW)
            }
            finder(2f,2f);finder(15f,2f);finder(2f,15f)
            addRect(11f,4f,13f,8f,Path.Direction.CW)
            addRect(4f,11f,8f,13f,Path.Direction.CW)
            addRect(11f,11f,15f,15f,Path.Direction.CW)
            addRect(17f,11f,22f,13f,Path.Direction.CW)
            addRect(17f,15f,19f,19f,Path.Direction.CW)
            addRect(11f,17f,15f,19f,Path.Direction.CW)
            addRect(11f,20f,13f,22f,Path.Direction.CW)
            addRect(16f,20f,19f,22f,Path.Direction.CW)
            addRect(20f,16f,22f,19f,Path.Direction.CW)
            addRect(20f,20f,22f,22f,Path.Direction.CW)
        }
    }
}
internal object HubMenuGeometry {
    fun panelWidth(available:Int,density:Float,fontScale:Float):Int =
        minOf(available.coerceAtLeast(1),(520*fontScale.coerceIn(1f,1.35f)*density).toInt().coerceAtLeast(1))
    data class Position(val x:Int,val y:Int)
    fun place(width:Int,height:Int,anchorRight:Int,anchorTop:Int,menuWidth:Int,menuHeight:Int,inset:Int):Position =
        Position((anchorRight-menuWidth).coerceIn(inset,maxOf(inset,width-menuWidth-inset)),
            anchorTop.coerceIn(inset,maxOf(inset,height-menuHeight-inset)))
}
