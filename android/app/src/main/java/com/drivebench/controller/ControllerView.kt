package com.drivebench.controller

import android.content.Context
import android.graphics.*
import android.os.Handler
import android.os.HandlerThread
import android.os.Looper
import android.os.SystemClock
import android.os.Trace
import android.view.*
import kotlin.math.*

class ControllerView internal constructor(
    context: Context,
    private val engine: ControlEngine,
    private val calibrated: () -> Boolean,
    private val onCancel: (PauseCause) -> Unit = {},
    private val onDelayedInput: () -> Unit = {},
    private val latency: AndroidLatencyTrace? = null,
    private val freshness: FreshnessLane? = null,
    private val surfaceAvailabilityChanged: ((Boolean) -> Unit)? = null,
    private val pedalDisplay: PedalDisplay? = null,
    private val showPedalHints: Boolean = false,
    private val onInputChanged: () -> Controls? = { null }
) : SurfaceView(context), SurfaceHolder.Callback {
    private val dispatchProgress=InputDispatchProgress()
    private var neutralHaptics: AndroidNeutralHaptics?=null
    private val neutralPedalHaptics=NeutralPedalHaptics({neutralHaptics?.request()},{neutralHaptics?.invalidate()})
    private val previewHandler=Handler(Looper.getMainLooper())
    private val hapticPreview=HapticSettingsPreview({ task,delay -> previewHandler.postDelayed(task,delay) },{ previewHandler.removeCallbacks(it) })
    var neutralHapticSettings=NeutralHapticSettings()
        set(value) {
            val next=value.normalized()
            if(field==next) return
            hapticPreview.cancel()
            field=next;neutralPedalHaptics.enabled=next.enabled;neutralHaptics?.configure(next)
        }
    var pedalVibrationEnabled: Boolean
        get()=neutralHapticSettings.enabled
        set(value) { neutralHapticSettings=neutralHapticSettings.copy(enabled=value) }
    fun touchSourceUs(nowUs: Long)=dispatchProgress.sourceForPublication(nowUs)
    private val density=resources.displayMetrics.density
    private val paint=Paint(Paint.ANTI_ALIAS_FLAG)
    private val left=RectF()
    private val right=RectF()
    private val scratch=RectF()
    private val font=Typeface.create("sans-serif-medium",Typeface.NORMAL)
    private val mint=Palette.throttle
    private val blue=Palette.steering
    private val red=Palette.brake
    // ControlEngine stays on Android's input-dispatch looper. This thread owns graphics only.
    @Volatile private var renderState=ControlRenderState()
    @Volatile private var rendering=false
    @Volatile private var surfaceGeneration=0L
    // Only the renderer holds this during a frame. The UI fences an unfinished
    // frame after withdrawing input and requesting shutdown, never during input.
    private val surfaceAccess = Any()
    internal val surfaceReady get() = rendering
    private var restoredAtMs = Long.MIN_VALUE
    private var renderThread: HandlerThread?=null
    private var renderHandler: Handler?=null
    internal var handbrake: RacingHandbrake? = null
        set(value) {
            field?.cancel()
            field = value
            setThrottleDirection(engine.throttleDirection)
        }
    internal var bottomObstruction = 0
        set(value) {
            if (field == value) return
            field = value
            // Moving a boundary beneath a stationary finger must never create a press.
            handbrake?.let { it.cancel(); publishRenderState() }
        }
    private val handbrakeSpace get() = if (handbrake == null) 0f else HANDBRAKE_HEIGHT + bottomObstruction / density
    private val touchInput=TouchInputDispatcher(engine) { x,y ->
        val w = width / density
        val h = height / density
        val limit = if (handbrake != null && x < handbrakeWidth(engine.mode, w))
            h - handbrakeSpace - HANDBRAKE_GAP else h
        drivingRoleAt(engine.mode, w, limit, x, y)
    }
    private val eventPointers = object : TouchPointers {
        var event: MotionEvent? = null
        override val count get() = checkNotNull(event).pointerCount
        override fun id(index: Int) = checkNotNull(event).getPointerId(index)
        override fun x(index: Int) = checkNotNull(event).getX(index) / density
        override fun y(index: Int) = checkNotNull(event).getY(index) / density
    }
    private var renderWidth=0f
    private var renderHeight=0f
    fun publishRenderState(controls: Controls = engine.output()) {
        neutralPedalHaptics.synchronize(engine,hapticsAvailable())
        captureRenderState(controls)
    }
    private fun captureRenderState(controls: Controls) {
        val previous = renderState
        val next = ControlRenderState.capture(engine, calibrated(), width, height, controls, previous,
            handbrakeSpace, handbrake?.held == true)
        if (next !== previous) renderState = next
    }
    private fun hapticsAvailable()=hasWindowFocus() && isShown
    private fun resetNeutralHaptics() { neutralPedalHaptics.reset() }
    internal fun clearInteractiveInput() {
        handbrake?.cancel()
        touchInput.clearForSuspension()
        dispatchProgress.reset()
        cancelNeutralHaptics()
        // Offline Touch has no periodic publication to clear a previously lit button.
        if (renderState.handbrakeHeld) captureRenderState(engine.output())
    }

    internal fun setHandbrakeVibration(mode: HandbrakeVibration) {
        if (mode == HandbrakeVibration.OFF) neutralHaptics?.cancelHandbrake()
        else handbrake?.settings?.let { neutralHaptics?.requestHandbrake(mode, it.strength) }
    }
    internal fun previewHandbrakeStrength(settings: HandbrakeSettings) {
        neutralHaptics?.requestHandbrake(settings.vibration, settings.strength, preview = true)
    }
    internal fun confirmHandbrakeVibration() { neutralHaptics?.confirmHandbrake() }
    fun cancelNeutralHaptics() {
        hapticPreview.cancel()
        resetNeutralHaptics()
        neutralHaptics?.cancelHandbrake()
    }
    fun setThrottleDirection(direction: ThrottleDirection) {
        if(engine.throttleDirection!=direction) {
            cancelNeutralHaptics()
            engine.throttleDirection=direction
        }
        contentDescription=context.getString(R.string.controller_controls_description,
            context.getString(if(direction==ThrottleDirection.UP) R.string.throttle_motion_up else R.string.throttle_motion_down)) +
            if (handbrake == null) "" else " " + context.getString(R.string.handbrake_description)
        publishRenderState()
    }
    val neutralVibrationCapabilities: HapticCapabilities get()=neutralHaptics?.capabilities ?: HapticCapabilities()
    val neutralVibrationStatus: String get()=neutralHaptics?.status ?: "Vibration worker unavailable"
    fun refreshNeutralVibration(onComplete: () -> Unit) { neutralHaptics?.refresh(onComplete) ?: onComplete() }
    fun previewNeutralVibration(onComplete: () -> Unit) {
        if(pedalVibrationEnabled) hapticPreview.request { testNeutralVibration(onComplete) }
    }
    fun testNeutralVibration(onComplete: () -> Unit) {
        if(pedalVibrationEnabled) neutralHaptics?.test(onComplete) ?: onComplete() else onComplete()
    }
    override fun onAttachedToWindow() {
        super.onAttachedToWindow()
        neutralHaptics=AndroidNeutralHaptics(context,neutralHapticSettings).also { it.start() }
    }
    override fun onDetachedFromWindow() {
        handbrake?.cancel()
        cancelNeutralHaptics();neutralHaptics?.close();neutralHaptics=null;super.onDetachedFromWindow()
    }
    override fun onWindowFocusChanged(hasWindowFocus: Boolean) {
        super.onWindowFocusChanged(hasWindowFocus)
        if(!hasWindowFocus) cancelNeutralHaptics() else neutralHaptics?.refresh()
    }
    private fun drawFrame(generation: Long, target: SurfaceHolder)=object : Runnable {
        override fun run() {
            val unavailable = synchronized(surfaceAccess) {
                if (!rendering || generation != surfaceGeneration) return
                drawCurrentFrame(target)
            }
            if (unavailable) displayUnavailable(generation)
            if(rendering && generation==surfaceGeneration) renderHandler?.postDelayed(this,33)
        }
    }

    private fun drawCurrentFrame(target: SurfaceHolder): Boolean {
        val state = renderState
        if (!target.surface.isValid || state.width <= 0 || state.height <= 0) return false
        Trace.beginSection("DriveBench.render")
        try {
            val canvas = target.lockCanvas() ?: return false
            try { drawPad(canvas, state) }
            finally { target.unlockCanvasAndPost(canvas) }
        } catch (error: RuntimeException) {
            if (error !is IllegalArgumentException && error !is IllegalStateException) throw error
            return true
        } finally { Trace.endSection() }
        return false
    }
    private fun displayUnavailable(generation: Long) {
        // Surface teardown can race lock/unlock. A current-surface failure is an explicit input-owner cancellation.
        if(rendering && generation==surfaceGeneration) post {
            if (rendering && generation == surfaceGeneration) {
                handbrake?.cancel()
                resetNeutralHaptics()
                engine.releaseAll("display unavailable")
                onCancel(PauseCause.DISPLAY_UNAVAILABLE)
            }
        }
    }
    init {
        isClickable=true; isFocusable=true;holder.addCallback(this)
        addOnLayoutChangeListener { _, left, top, _, _, oldLeft, oldTop, _, _ ->
            if (left != oldLeft || top != oldTop) {
                engine.offsetTouchFrame((oldLeft - left) / density, (oldTop - top) / density)
                publishRenderState()
            }
        }
    }
    override fun surfaceCreated(holder: SurfaceHolder) {
        if (surfaceGeneration != 0L) restoredAtMs = SystemClock.uptimeMillis()
        renderThread=HandlerThread("DriveBenchRender").also { it.start() }
        renderHandler=Handler(renderThread!!.looper);rendering=true
        val generation = ++surfaceGeneration
        surfaceAvailabilityChanged?.invoke(true)
        renderHandler!!.post(drawFrame(generation,holder))
    }
    override fun surfaceChanged(holder: SurfaceHolder,format: Int,width: Int,height: Int) { publishRenderState() }
    override fun surfaceDestroyed(holder: SurfaceHolder) {
        rendering = false
        surfaceGeneration++
        val worker = renderThread
        try {
            if (surfaceAvailabilityChanged != null) surfaceAvailabilityChanged.invoke(false)
            else {
                clearInteractiveInput()
                onCancel(PauseCause.TOUCH_CANCELLED)
            }
        } finally {
            renderHandler?.removeCallbacksAndMessages(null)
            worker?.quitSafely()
            renderHandler = null
            renderThread = null
            try { worker?.join(250) }
            catch (_: InterruptedException) { Thread.currentThread().interrupt() }
            // A timeout or interruption is not proof of exit. Drain only a
            // frame already inside the holder. Later entries fail the generation check.
            if (worker?.isAlive == true) synchronized(surfaceAccess) { }
        }
    }
    override fun onSizeChanged(w: Int,h: Int,oldw: Int,oldh: Int) {
        super.onSizeChanged(w,h,oldw,oldh)
        handbrake?.cancel()
        // Roles are assigned on DOWN, not by current pad bounds. A layout resize must
        // not erase live pointers and force a new DOWN; real UP/CANCEL remains authoritative.
        publishRenderState()
    }
    private fun drawPad(canvas: Canvas,state: ControlRenderState) {
        canvas.drawColor(Palette.asphalt)
        renderWidth=state.width/density;renderHeight=state.height/density
        left.set(0f,0f,renderWidth/2-CONTROL_GAP_DP/2,renderHeight)
        right.set(renderWidth/2+CONTROL_GAP_DP/2,0f,renderWidth,renderHeight)
        val buttonTop = renderHeight - state.handbrakeSpace
        if (state.handbrakeSpace > 0f) {
            left.bottom = buttonTop - HANDBRAKE_GAP
            right.bottom = if (state.mode == DrivingMode.GYRO) left.bottom else buttonTop + HANDBRAKE_HEIGHT
            renderHeight = right.bottom
        }
        canvas.save(); canvas.scale(density,density)
        val output=state.controls
        val inverted = pedalDisplay?.inverted ?: emptySet()
        val hints = showPedalHints && output.throttle == 0f && output.brake == 0f
        if (state.mode == DrivingMode.TOUCH) {
            card(canvas,left,"STEERING",blue)
            drawSteering(canvas,left,output.steering,left.height() < 156f)
            lane(canvas, right, output.throttle, output.brake, true,
                PedalFill.TOUCH_THROTTLE in inverted, PedalFill.TOUCH_BRAKE in inverted)
            if (hints) pedalHints(canvas, right, state.throttleDirection)
        } else {
            lane(canvas, left, output.brake, 0f, false, PedalFill.GYRO_BRAKE in inverted)
            lane(canvas, right, output.throttle, 0f, false, PedalFill.GYRO_THROTTLE in inverted)
            if (hints) {
                pedalHints(canvas, left)
                pedalHints(canvas, right)
            }
            val centerX=renderWidth/2
            paint.color=blue; paint.strokeWidth=3f
            canvas.drawLine(centerX-54,left.bottom-20,centerX+54,left.bottom-20,paint)
            paint.color=Color.WHITE
            canvas.drawCircle(centerX+output.steering*54,left.bottom-20,6f,paint)
        }
        for (i in state.contacts.indices) {
            val point = state.contacts[i]
            val color=if (point.role==Role.BRAKE ||
                (point.role==Role.PEDALS && output.brake>0f) ||
                (point.role==Role.THROTTLE && state.needsNeutral)) red else if (point.role == Role.STEER) blue else mint
            paint.color=color; paint.strokeWidth=2f; paint.style=Paint.Style.STROKE
            canvas.drawCircle(point.originX,point.originY,10f,paint)
            if (point.role == Role.STEER) canvas.drawLine(point.originX,point.originY,point.x,point.y,paint)
            paint.style=Paint.Style.FILL; paint.color=Color.argb(85,Color.red(color),Color.green(color),Color.blue(color))
            canvas.drawCircle(point.x,point.y,25f,paint)
            paint.color=color; canvas.drawCircle(point.x,point.y,8f,paint)
        }
        if (state.handbrakeSpace > 0f)
            drawHandbrake(canvas, handbrakeWidth(state.mode, renderWidth), buttonTop, state.height / density, state.handbrakeHeld)
        canvas.restore()
    }

    private fun drawHandbrake(canvas: Canvas, width: Float, top: Float, bottom: Float, held: Boolean) {
        // Extend the lower radii beyond the surface. Only the top and side strokes are visible.
        scratch.set(.5f, top + .5f, width - .5f, bottom + 12f)
        paint.style = Paint.Style.FILL
        paint.color = if (held) 0xffb53040.toInt() else 0xff21323f.toInt()
        canvas.drawRoundRect(scratch, 10f, 10f, paint)
        paint.style = Paint.Style.STROKE
        paint.strokeWidth = if (held) 2f else 1f
        paint.color = if (held) 0xffff9296.toInt() else 0xff405460.toInt()
        canvas.drawRoundRect(scratch, 10f, 10f, paint)
        val ink = if (held) Color.WHITE else 0xffff999c.toInt()
        val cx = width / 2
        val cy = top + HANDBRAKE_HEIGHT / 2
        val x = cx - minOf(65f, width * .39f)
        paint.color = ink
        paint.strokeWidth = 1.8f
        paint.strokeCap = Paint.Cap.ROUND
        canvas.drawCircle(x, cy, 8f, paint)
        scratch.set(x-12f, cy-12f, x+12f, cy+12f)
        canvas.drawArc(scratch, 137f, 86f, false, paint)
        canvas.drawArc(scratch, -43f, 86f, false, paint)
        canvas.drawLine(x, cy-4f, x, cy+1f, paint)
        canvas.drawPoint(x, cy+4f, paint)
        paint.strokeCap = Paint.Cap.BUTT
        text(canvas, "HANDBRAKE", cx, cy+5f, 14f, ink, (cx-x-16f)*2)
    }

    private fun card(canvas: Canvas,rect: RectF,title: String,color: Int) {
        paint.style=Paint.Style.FILL;paint.color=Palette.pad;canvas.drawRoundRect(rect,18f,18f,paint)
        scratch.set(rect.left+.5f,rect.top+.5f,rect.right-.5f,rect.bottom-.5f)
        paint.style=Paint.Style.STROKE;paint.strokeWidth=1f;paint.color=Palette.padEdge;canvas.drawRoundRect(scratch,18f,18f,paint)
        paint.style=Paint.Style.FILL
        text(canvas,title,rect.centerX(),rect.top+25f,13f,color,rect.width()-20f)
    }
    private fun drawSteering(canvas: Canvas,rect: RectF,value: Float,compact: Boolean) {
        val middle=rect.centerY();val span=rect.width()*.33f
        paint.strokeWidth=4f;paint.strokeCap=Paint.Cap.ROUND;paint.color=Palette.steeringTrack
        canvas.drawLine(rect.centerX()-span,middle,rect.centerX()+span,middle,paint)
        paint.color=blue;canvas.drawCircle(rect.centerX()+value*span,middle,15f,paint)
        val width = rect.width()-20f
        if (!compact) {
            text(canvas,"←  DRAG TO STEER  →",rect.centerX(),middle-34f,17f,Color.WHITE,width)
            text(canvas,"Start anywhere · Release to center",rect.centerX(),rect.bottom-22f,12f,Color.LTGRAY,width)
        } else if (rect.height() >= 84f) {
            text(canvas,"←  DRAG TO STEER  →",rect.centerX(),middle+35f,16f,Color.WHITE,width)
        }
    }
    // Renderer-owned paths follow the immutable frame geometry, never the input owner.
    private val brakeClip = android.graphics.Path()
    private val pedalClip = android.graphics.Path()
    private var clipWidth = -1f
    private var clipHeight = -1f
    private val laneFont = Palette.semibold

    private fun pedalHints(canvas: Canvas, bounds: RectF, touch: ThrottleDirection? = null) {
        val width = bounds.width() - 20f
        val size = minOf(13f, renderHeight / 6f)
        val y = maxOf(bounds.centerY(), minOf(23f, renderHeight * .4f) + size * 1.3f)
        if (touch == null) {
            text(canvas, "↑ Slide up", bounds.centerX(), y, size, Palette.muted, width)
        } else {
            val throttle = if (touch == ThrottleDirection.UP) "↑ Slide up to accelerate" else "↓ Slide down to accelerate"
            text(canvas, throttle, bounds.centerX(), y, size, Palette.muted, width)
            text(canvas, "← Slide left to brake", bounds.centerX(), y + size * 1.35f, size, Palette.muted, width)
        }
    }

    private fun lane(canvas: Canvas, bounds: RectF, level: Float, crossover: Float, combined: Boolean,
                     invertLevel: Boolean, invertCrossover: Boolean = false) {
        if (clipWidth != renderWidth || clipHeight != renderHeight) {
            clipWidth = renderWidth
            clipHeight = renderHeight
            brakeClip.rewind()
            pedalClip.rewind()
            brakeClip.addRoundRect(left, 16f, 16f, android.graphics.Path.Direction.CW)
            pedalClip.addRoundRect(right, 16f, 16f, android.graphics.Path.Direction.CW)
        }
        val brake = bounds === left
        paint.style = Paint.Style.FILL
        paint.color = Palette.pad
        canvas.drawRoundRect(bounds, 16f, 16f, paint)
        if (level > 0f || crossover > 0f) {
            canvas.save()
            canvas.clipPath(if (brake) brakeClip else pedalClip)
            if (level > 0f) {
                paint.color = if (brake) red else mint
                paint.alpha = 230
                val height = bounds.height() * level
                val top = if (invertLevel) bounds.top else bounds.bottom - height
                canvas.drawRect(bounds.left, top, bounds.right, if (invertLevel) top + height else bounds.bottom, paint)
            }
            if (crossover > 0f) {
                paint.color = red
                paint.alpha = 153
                val width = bounds.width() * crossover
                val start = if (invertCrossover) bounds.right - width else bounds.left
                canvas.drawRect(start, bounds.top, start + width, bounds.bottom, paint)
            }
            canvas.restore()
        }
        paint.color = Palette.asphalt
        paint.alpha = 128
        for (i in 1..3) {
            val y = bounds.height() * i / 4f
            canvas.drawRect(bounds.left + 10f, y, bounds.right - 10f, y + 1f, paint)
        }
        paint.color = Palette.padEdge
        paint.strokeWidth = 1f
        paint.style = Paint.Style.STROKE
        scratch.set(bounds)
        scratch.inset(.5f, .5f)
        canvas.drawRoundRect(scratch, 16f, 16f, paint)
        paint.style = Paint.Style.FILL
        val labelY = minOf(23f, renderHeight * .4f)
        val filled = level > if (invertLevel) labelY / renderHeight else 1f - labelY / renderHeight
        paint.typeface = laneFont
        paint.textSize = minOf(14f, labelY * .7f, (bounds.width() - 28f) / 8f).coerceAtLeast(1f)
        if (brake || combined) {
            paint.textAlign = Paint.Align.LEFT
            val distance = 32f / bounds.width()
            val covered = crossover > (if (invertCrossover) 1f - distance else distance)
            paint.color = if (filled || covered) Palette.asphalt else red
            canvas.drawText("Brake", bounds.left + 14f, labelY, paint)
        }
        if (!brake) {
            paint.textAlign = Paint.Align.RIGHT
            val distance = 52f / bounds.width()
            val covered = crossover > (if (!invertCrossover) 1f - distance else distance)
            paint.color = if (filled || covered) Palette.asphalt else mint
            canvas.drawText("Throttle", bounds.right - 14f, labelY, paint)
        }
    }

    private fun text(canvas: Canvas,value: String,x: Float,y: Float,size: Float,color: Int,width: Float = renderWidth-20f) {
        paint.style=Paint.Style.FILL;paint.textAlign=Paint.Align.CENTER;paint.textSize=size;paint.color=color
        paint.typeface=font
        val available = width.coerceAtLeast(1f)
        val measured = paint.measureText(value)
        if (measured > available) paint.textSize *= available/measured
        canvas.drawText(value,x,y,paint)
    }
    override fun onTouchEvent(event: MotionEvent): Boolean {
        val entryNs = if (BuildConfig.DB11) SystemClock.elapsedRealtimeNanos() else 0L
        if ((!rendering && surfaceGeneration != 0L) || event.eventTime < restoredAtMs) return true
        val artStart = if (BuildConfig.ART_ENGINEERING) ArtLabTrace.nowUs() else 0L
        val run = latency?.active
        val csv = run?.hasRoom == true
        val callbackUs = if (csv || freshness != null) SystemClock.elapsedRealtimeNanos()/1000 else 0L
        val touchAt = if (csv) callbackUs else 0L
        val hadContacts = engine.hasContacts
        val action=when(event.actionMasked) {
            MotionEvent.ACTION_DOWN->TouchAction.DOWN
            MotionEvent.ACTION_POINTER_DOWN->TouchAction.POINTER_DOWN
            MotionEvent.ACTION_MOVE->TouchAction.MOVE
            MotionEvent.ACTION_POINTER_UP->TouchAction.POINTER_UP
            MotionEvent.ACTION_UP->TouchAction.UP
            MotionEvent.ACTION_CANCEL->TouchAction.CANCEL
            MotionEvent.ACTION_OUTSIDE->TouchAction.OUTSIDE
            else->return true
        }
        val isPosition=action==TouchAction.DOWN || action==TouchAction.POINTER_DOWN || action==TouchAction.MOVE
        // Read elapsed before uptime: scheduling delay between these calls can only make the mapped source older.
        val elapsedBeforeUs=SystemClock.elapsedRealtimeNanos()/1000
        val uptime = SystemClock.uptimeMillis()
        if (BuildConfig.ART_ENGINEERING && artStart > 0)
            ArtLabTrace.active?.add(ArtLabTrace.Stage.TOUCH_EVENT_AGE, elapsedBeforeUs, (uptime - event.eventTime) * 1_000)
        val positionsAreFresh=if(isPosition || action==TouchAction.POINTER_UP)
            dispatchProgress.position(event.eventTime,uptime,elapsedBeforeUs) else true
        freshness?.mark(FreshnessMark.TOUCH, callbackUs, event.eventTime, uptime - event.eventTime,
            action.ordinal.toLong(), if (positionsAreFresh) 1 else 0)
        if (BuildConfig.FLIGHT_RECORDER) {
            val eventAgeUs=(SystemClock.uptimeMillis()-event.eventTime)*1000
            AndroidFlight.recorder.add(FlightKind.INPUT_CAPTURE, elapsedBeforeUs,
                a=eventAgeUs, b=action.ordinal.toLong(), flags=event.pointerCount,
                reason=if(eventAgeUs>50_000) FlightReason.INPUT_DELAY else FlightReason.NONE,
                incident=eventAgeUs>50_000)
        }
        eventPointers.event = event
        val acquired = try {
            touchInput.dispatch(action, event.actionIndex, eventPointers, positionsAreFresh)
        } finally { eventPointers.event = null }
        val brake = handbrake
        val wasHeld = brake?.held == true
        if (brake != null && !touchInput.awaitingDown) {
            val stamp = if (positionsAreFresh) InputEventTime.positiveElapsedUs(event.eventTime, uptime, elapsedBeforeUs) else 0L
            brake.dispatch(event, action, engine, density, handbrakeWidth(engine.mode, width / density),
                height / density - handbrakeSpace, stamp, elapsedBeforeUs)
        }
        // A stale move never publishes. UP still releases the relevant contact immediately.
        // CANCEL/OUTSIDE keep their existing Stop path below.
        val publishTouch = when (action) {
            TouchAction.CANCEL, TouchAction.OUTSIDE -> {
                if (touchAt != 0L) latency?.clearTouch()
                false
            }
            TouchAction.UP, TouchAction.POINTER_UP -> hadContacts
            else -> positionsAreFresh && (hadContacts || acquired)
        }
        run?.compact?.input?.touch(callbackUs, (uptime - event.eventTime) * 1_000,
            SystemClock.elapsedRealtimeNanos() / 1000 - callbackUs, isPosition && !positionsAreFresh, publishTouch)
        if (isPosition && !positionsAreFresh) onDelayedInput()
        val publishedControls = if (publishTouch) {
            if (touchAt != 0L) latency?.touch(touchAt)
            val trace = run?.precision
            if (trace == null) onInputChanged() else {
                val precise = android.os.Build.VERSION.SDK_INT >= 34
                val raw = if (android.os.Build.VERSION.SDK_INT >= 34) event.eventTimeNanos else event.eventTime * 1_000_000L
                val before = SystemClock.elapsedRealtimeNanos()
                val uptimeNs = System.nanoTime()
                trace.begin(entryNs, raw, before - uptimeNs, SystemClock.elapsedRealtimeNanos() - uptimeNs,
                    if (precise) 1L else 1_000_000L, event.historySize)
                try { onInputChanged() } finally { trace.end() }
            }
        } else null
        // Keep platform haptics after the input publication, as for the analog pads.
        if (!wasHeld && brake?.held == true) brake.engagementFeedback()
        if (acquired) {
            // A split child receives DOWN even if a Truck button owns another finger.
            // Request only after publication. Android restores batching at stream end.
            if (action == TouchAction.DOWN && publishedControls != null &&
                event.isFromSource(InputDevice.SOURCE_TOUCHSCREEN)) {
                requestUnbufferedDispatch(event)
            }
            performHapticFeedback(HapticFeedbackConstants.KEYBOARD_TAP)
        }
        when(action) {
            TouchAction.DOWN,TouchAction.POINTER_DOWN->parent?.requestDisallowInterceptTouchEvent(true)
            TouchAction.UP-> { parent?.requestDisallowInterceptTouchEvent(false);performClick() }
            TouchAction.CANCEL-> { parent?.requestDisallowInterceptTouchEvent(false);onCancel(PauseCause.TOUCH_CANCELLED) }
            TouchAction.OUTSIDE-> { parent?.requestDisallowInterceptTouchEvent(false);onCancel(PauseCause.TOUCH_OUTSIDE) }
            else->Unit
        }
        val output = publishedControls ?: engine.output()
        if(positionsAreFresh && (isPosition || action==TouchAction.POINTER_UP))
            neutralPedalHaptics.position(engine,output,hapticsAvailable(),SystemClock.elapsedRealtime())
        else neutralPedalHaptics.synchronize(engine,hapticsAvailable())
        captureRenderState(output)
        if (BuildConfig.ART_ENGINEERING) ArtLabTrace.active?.elapsed(ArtLabTrace.Stage.TOUCH_DISPATCH, artStart)
        return true
    }
    override fun performClick(): Boolean {super.performClick();return true}
}
