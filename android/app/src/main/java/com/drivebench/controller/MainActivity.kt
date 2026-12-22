package com.drivebench.controller

import android.app.Activity
import android.app.AlertDialog
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.content.IntentFilter
import android.content.pm.PackageManager
import android.content.res.ColorStateList
import android.graphics.Typeface
import android.graphics.drawable.Drawable
import android.graphics.drawable.GradientDrawable
import android.graphics.drawable.InsetDrawable
import android.graphics.drawable.RippleDrawable
import android.hardware.Sensor
import android.hardware.SensorEvent
import android.hardware.SensorEventListener
import android.hardware.SensorManager
import android.hardware.display.DisplayManager
import android.os.*
import android.text.TextUtils
import android.util.TypedValue
import android.view.*
import android.widget.*
import android.window.OnBackInvokedCallback
import android.window.OnBackInvokedDispatcher
import androidx.core.content.ContextCompat
import androidx.core.content.edit
import androidx.core.view.ViewCompat
import androidx.core.view.WindowCompat
import androidx.core.view.WindowInsetsCompat
import com.drivebench.controller.ConnectionPolicy.Badge
import java.util.concurrent.atomic.AtomicBoolean
import kotlin.math.roundToInt

private const val UDP_RATE_PREFERENCE = "udp_rate_hz"
private const val DEFAULT_TRAVEL_DP = 76
private const val DEFAULT_GYRO_ANGLE = 30
private const val DEFAULT_GYRO_INVERTED = false

class MainActivity : Activity() {
    private val engine = ControlEngine()
    private val gyro = PhoneConnection.gyro
    private lateinit var manager: SensorManager
    private var sensor: Sensor? = null
    private var sensorThread: HandlerThread? = null
    private var motionInput: MotionInput? = null
    private var observedInvalidGyroNs = 0L
    private var lastGyroSample: RotationSample? = null
    private var lastGyroEvaluationNs = 0L
    private var gyroDisplayRotation: Int? = null
    private var gyroPoseSinceNs = 0L
    private val gyroDisplayListener = object : DisplayManager.DisplayListener {
        override fun onDisplayAdded(displayId: Int) = Unit
        override fun onDisplayRemoved(displayId: Int) = Unit
        override fun onDisplayChanged(displayId: Int) {
            if (window.decorView.display?.displayId == displayId) updateGyroDisplay()
        }
    }
    private lateinit var pad: ControllerView
    private lateinit var centerButton: ImageButton
    private lateinit var pauseButton: ImageButton
    private lateinit var connectionButton: Button
    private lateinit var connectionStatus: LinearLayout
    private lateinit var headerActions: LinearLayout
    private lateinit var practiceLabel: TextView
    private lateinit var hudMessage: TextView
    private val cockpitHud = CockpitHud()
    private val latency = PhoneConnection.latency
    private var stoppedLatency: AndroidLatencyTrace.Run? = null
    private lateinit var link: PhoneLink
    private var controlCenter: ControlCenterPanel? = null
    private var profile = DrivingProfile.STANDARD
    private var truckStrip: TruckStrip? = null
    private var handbrakeSettings = HandbrakeSettings()
    private val digitalCockpit get() = truckStrip != null || handbrakeSettings.show
    private var racingClearance = 0
    private var bottomObstruction = 0
    private lateinit var cockpitRoot: LinearLayout
    private lateinit var cockpitHost: FrameLayout
    private var settingsBackCallback: OnBackInvokedCallback? = null
    private var cancelingSettingsTouches = false
    private var refreshPanelConnection: ((LinkView, Badge, String) -> Unit)? = null
    private var resumed = false
    private var inputAvailable = false
    private var inputAvailableSinceNs = Long.MAX_VALUE
    private var pendingVisibleConnection: (PhoneLink.() -> Unit)? = null
    private var touchCancelPending = false
    private val resolveTouchCancel = Runnable {
        if (touchCancelPending) {
            touchCancelPending = false
            updateInputAvailability()
        }
    }
    private val screenReceiver = object : BroadcastReceiver() {
        override fun onReceive(context: Context, intent: Intent) { onInteractionChanged() }
    }
    private val inputHandler=Handler(Looper.getMainLooper())
    private val inputCadence = InputPublicationCadence()
    private var nextPublicationId = 0L
    private var fallbackDueUptimeMs = 0L
    private var fallbackQueued = false
    private val inputDiagnostics get() = latency.active?.compact?.input
    private fun inputBoundary(kind: InputBoundary, value: Long, more: Long = 0) {
        inputDiagnostics?.boundary(kind, inputTimeUs(), value, more)
    }
    private fun recordCalibration() {
        inputDiagnostics?.calibration(inputTimeUs(), gyro)
    }
    private fun inputTimeUs() = SystemClock.elapsedRealtimeNanos() / 1000
    private val prefs by lazy { getSharedPreferences("controls", Context.MODE_PRIVATE) }
    private val hapticPreferences by lazy { NeutralHapticPreferences(prefs) }
    private val throttleDirectionPreferences by lazy { ThrottleDirectionPreferences(prefs) }
    // Touch, motion delivery, and the fallback publish from the input looper.
    // A stalled looper cannot renew its snapshot from the renderer or UDP worker.
    private val inputPulse = Runnable {
        fallbackQueued = false
        if (needsInputPulse()) {
            val entered = inputTimeUs()
            val uptime = SystemClock.uptimeMillis()
            val remaining = inputCadence.fallbackDelayMs(uptime)
            if (!BuildConfig.MINIMAL_DIAGNOSTICS) link.freshness.main.mark(FreshnessMark.FALLBACK_ENTER,
                entered, fallbackDueUptimeMs, uptime, remaining)
            inputDiagnostics?.fallback(entered, uptime, fallbackDueUptimeMs, remaining == 0L)
            if (remaining == 0L) publishInput(PublicationSource.FALLBACK)
            syncInputPulse()
        }
    }
    private fun needsInputPulse() = resumed && inputAvailable &&
        (link.view.connected || engine.mode == DrivingMode.GYRO && gyro.calibrated)

    private fun enqueueInputPulse(): Boolean {
        // Only the modal's neutral publication may pass a pending traversal barrier.
        // Keep ordinary driving in order with synchronous touch and lifecycle work.
        val message = Message.obtain(inputHandler, inputPulse)
        message.isAsynchronous = controlCenter != null
        return inputHandler.sendMessageAtTime(message, fallbackDueUptimeMs)
    }

    private fun requeueInputPulseForModalChange() {
        if (!fallbackQueued) return
        inputHandler.removeCallbacks(inputPulse)
        fallbackQueued = enqueueInputPulse() // preserve the original due time
    }

    private fun syncInputPulse(reschedule: Boolean = false) {
        val needed = needsInputPulse()
        if (fallbackQueued && (!needed || reschedule)) {
            inputHandler.removeCallbacks(inputPulse)
            fallbackQueued = false
        }
        if (!needed) {
            inputCadence.reset()
            return
        }
        if (fallbackQueued) return
        val uptime = SystemClock.uptimeMillis()
        fallbackDueUptimeMs = uptime + inputCadence.fallbackDelayMs(uptime)
        fallbackQueued = enqueueInputPulse()
        if (!BuildConfig.MINIMAL_DIAGNOSTICS)
            link.freshness.main.mark(FreshnessMark.FALLBACK_QUEUED, inputTimeUs(), fallbackDueUptimeMs)
    }

    private fun publishInput(source: PublicationSource, neutralControls: Boolean = controlCenter != null || connectionHub != null,
                             render: Boolean = true): Controls? {
        val diagnostics = inputDiagnostics
        val entered = if (diagnostics != null) inputTimeUs() else 0L
        if (!inputAvailable) {
            if (render) pad.publishRenderState()
            diagnostics?.publication(source, entered, inputTimeUs(), null)
            return null
        }
        val artPublish = if (BuildConfig.ART_ENGINEERING) ArtLabTrace.nowUs() else 0L
        val publicationId = ++nextPublicationId
        val history = if (BuildConfig.MINIMAL_DIAGNOSTICS) null else link.freshness.main
        history?.mark(FreshnessMark.PUBLISH_START, inputTimeUs(), publicationId, source.ordinal.toLong(), engine.mode.ordinal.toLong())
        var published = false
        var recordedSnapshot: PhoneSnapshot? = null
        if (!BuildConfig.MINIMAL_DIAGNOSTICS) Trace.beginSection("DriveBench.input")
        return try {
            val sample = motionInput?.latest?.takeIf { it.timestamp >= maxOf(inputAvailableSinceNs, gyroPoseSinceNs) }
            val now = SystemClock.elapsedRealtimeNanos()
            // Use the new sensor sample once. Re-evaluate a held sample at the existing
            // interval so touch bursts cannot repeatedly advance the gyro filter.
            val invalidAt = motionInput?.invalidMeasurementNs ?: 0L
            val stateBeforeSample = link.view
            val restoringPosture = stateBeforeSample.posturePending || stateBeforeSample.postureGrant && engine.paused
            if (restoringPosture && (sample == null || now - sample.timestamp !in 0..50_000_000L ||
                    invalidAt > observedInvalidGyroNs)) {
                link.prepareControls(if (invalidAt > observedInvalidGyroNs) PauseCause.GYRO_MEASUREMENT_INVALID else PauseCause.GYRO_DELAY)
            }
            observedInvalidGyroNs = maxOf(observedInvalidGyroNs, invalidAt)
            if (engine.mode == DrivingMode.GYRO && sample != null &&
                now - sample.timestamp in 0..50_000_000L &&
                gyroEvaluationDue(sample, lastGyroSample, now, lastGyroEvaluationNs)
            ) {
                val artGyro = if (BuildConfig.ART_ENGINEERING) ArtLabTrace.nowUs() else 0L
                val calculationStart = if (diagnostics != null) inputTimeUs() else 0L
                val wasUsable = gyro.referenceUsable
                engine.gyroSteering = gyro.sample(sample, now, diagnostics?.observeFilter(now))
                if (diagnostics != null) {
                    val duration = inputTimeUs() - calculationStart
                    val state = link.view
                    diagnostics.evaluated(sample, now, duration, state.phase == DrivePhase.DRIVING && state.armed)
                    diagnostics.calibration(now / 1000, gyro)
                }
                if (BuildConfig.ART_ENGINEERING) ArtLabTrace.active?.elapsed(ArtLabTrace.Stage.GYRO_CALCULATION, artGyro)
                if (wasUsable && !gyro.referenceUsable && link.view.connected) {
                    // Use a full release rather than the fast freshness recovery, which can
                    // otherwise resume with held controls. Preserve the manually chosen center.
                    if (gyro.gravityReference == GravityReference.FLAT_SAMPLE && !neutralControls)
                        link.suspendGyroPosture()
                    else link.prepareControls(gyro.gravityReference.lossCause())
                    engine.setPaused(true)
                    engine.releaseAll()
                }
                lastGyroSample = sample
                lastGyroEvaluationNs = now
            }
            engine.gyroReady=gyro.calibrated && gyro.referenceUsable
            if (stateBeforeSample.postureGrant && engine.paused && engine.mode == DrivingMode.GYRO &&
                link.view.postureGrant && !engine.gyroReady) {
                link.prepareControls(if (gyro.needsUpright) PauseCause.GYRO_REFERENCE_FLAT else PauseCause.GYRO_DELAY)
            }
            val connection = link.view
            val nowUs = now / 1000
            val sensorUs = (sample?.timestamp ?: 0L) / 1000
            val touchUs = if (engine.mode == DrivingMode.TOUCH) pad.touchSourceUs(nowUs) else 0L
            val precision = if (BuildConfig.DB11) latency.active?.precision else null
            val creating = if (precision != null) inputTimeUs() else 0L
            val snapshot = engine.inputForSession(
                connection, nowUs, touchUs, sensorUs,
                inputAvailable, publicationId,
                gyroPoseNeutral = sample != null && sample === lastGyroSample && gyro.measuredNeutral, gyroAngle = gyro.rawGravityAngle
            )
            precision?.created(publicationId, creating, inputTimeUs())
            if (latency.active != null && (snapshot?.enabled != true || neutralControls)) latency.clearTouch()
            if (snapshot != null) {
                val visible = if (neutralControls && snapshot.controls !== Controls.NEUTRAL)
                    snapshot.copy(controls = Controls.NEUTRAL) else snapshot
                if (diagnostics != null) {
                    visible.diagnosticSensorNs = sample?.timestamp ?: 0L
                    if (sample?.capture === diagnostics) visible.diagnosticSensorCallbackUs = sample.callbackUs
                    if (sample != null && sample === lastGyroSample)
                        visible.diagnosticSensorConsumedUs = lastGyroEvaluationNs / 1000
                    recordedSnapshot = visible
                }
                link.publish(visible, diagnostics != null, if (neutralControls) null else this)
                if (BuildConfig.ART_ENGINEERING && source == PublicationSource.GYRO && sample != null)
                    ArtLabTrace.active?.elapsed(ArtLabTrace.Stage.GYRO_SAMPLE_TO_PUBLICATION, sample.timestamp / 1_000)
                history?.mark(FreshnessMark.PUBLISH_VISIBLE, inputTimeUs(), publicationId, snapshot.producedUs,
                    snapshot.armGeneration, snapshot.recoveryEpoch, snapshot.disabledReason.ordinal.toLong())
                published = true
            }
            inputCadence.published(SystemClock.uptimeMillis())
            if (render) pad.publishRenderState(snapshot?.controls ?: engine.output())
            snapshot?.controls
        } finally {
            if (BuildConfig.ART_ENGINEERING) ArtLabTrace.active?.elapsed(ArtLabTrace.Stage.INPUT_PUBLICATION, artPublish)
            if (!BuildConfig.MINIMAL_DIAGNOSTICS) Trace.endSection()
            diagnostics?.publication(source, entered, inputTimeUs(), recordedSnapshot)
            history?.mark(FreshnessMark.PUBLISH_END, inputTimeUs(), publicationId, if (published) 1 else 0)
        }
    }
    private val readoutSchedule = CockpitReadoutSchedule(::inputTimeUs, { task, delay -> inputHandler.postDelayed(task, delay) },
        { inputHandler.removeCallbacks(it) }) { if (resumed) refreshReadout() }
    private val statusRefreshPending = java.util.concurrent.atomic.AtomicBoolean()
    private val statusRefresh = Runnable {
        statusRefreshPending.set(false)
        if (resumed) refreshReadout()
    }
    private fun requestStatusRefresh() {
        if (statusRefreshPending.compareAndSet(false, true)) inputHandler.post(statusRefresh)
    }

    private val pedalDisplay by lazy { PedalDisplay(prefs) }
    private var firstLaunch = false

    override fun onRetainNonConfigurationInstance(): Any = firstLaunch

    override fun onCreate(state: Bundle?) {
        super.onCreate(state)
        if (BuildConfig.FLIGHT_RECORDER) AndroidFlight.start(applicationContext)
        link = PhoneConnection.link(this)
        link.udpRate = UdpRate.fromHz(prefs.getInt(UDP_RATE_PREFERENCE, UdpRate.DEFAULT.hz))
        inputCadence.useRate(link.udpRate)
        engine.setMode(PhoneConnection.mode)
        engine.bindConnection(link.view)
        window.addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
        WindowCompat.setDecorFitsSystemWindows(window, false)
        if (Build.VERSION.SDK_INT >= 28) {
            window.attributes = window.attributes.apply {
                layoutInDisplayCutoutMode = if (Build.VERSION.SDK_INT >= 30)
                    WindowManager.LayoutParams.LAYOUT_IN_DISPLAY_CUTOUT_MODE_ALWAYS
                else WindowManager.LayoutParams.LAYOUT_IN_DISPLAY_CUTOUT_MODE_SHORT_EDGES
            }
        }
        manager = getSystemService(SENSOR_SERVICE) as SensorManager
        sensor = manager.getDefaultSensor(Sensor.TYPE_GAME_ROTATION_VECTOR)
            ?: manager.getDefaultSensor(Sensor.TYPE_ROTATION_VECTOR)
        engine.travel = prefs.getFloat("travel", DEFAULT_TRAVEL_DP.toFloat())
        engine.pedalSettings = AdaptivePedalSettings.from(
            prefs.getFloat("adaptive_pedal_travel_dp",120f),
            prefs.getFloat("adaptive_pedal_crossover_dp",35f),
            prefs.getFloat("adaptive_pedal_curve",1f))
        engine.throttleDirection=throttleDirectionPreferences.load()
        gyro.fullTurnDegrees = prefs.getFloat("angle", DEFAULT_GYRO_ANGLE.toFloat()).toDouble()
        gyro.inverted = prefs.getBoolean("invert", DEFAULT_GYRO_INVERTED)
        firstLaunch = lastNonConfigurationInstance as? Boolean ?: pedalDisplay.beginLaunch(this)
        buildInterface()
        ContextCompat.registerReceiver(this, screenReceiver, IntentFilter(Intent.ACTION_SCREEN_ON).apply {
            addAction(Intent.ACTION_SCREEN_OFF)
            addAction(Intent.ACTION_USER_PRESENT)
        }, ContextCompat.RECEIVER_NOT_EXPORTED)
    }

    private fun buildInterface() {
        val sideGutter = dp(6)
        val root = LinearLayout(this).apply {
            isMotionEventSplittingEnabled = true
            orientation = LinearLayout.VERTICAL
            setBackgroundColor(Palette.asphalt)
            setPadding(sideGutter, 0, sideGutter, 0)
        }
        val header = LinearLayout(this).apply {
            gravity = Gravity.CENTER_VERTICAL
            isBaselineAligned = false
        }
        connectionStatus = LinearLayout(this).apply { gravity = Gravity.CENTER_VERTICAL }
        practiceLabel = label("", 12f, Palette.practice).apply {
            maxWidth = dp(112)
            typeface = Palette.medium
            setPadding(0, 0, 0, dp(8))
            maxLines = 2
            ellipsize = TextUtils.TruncateAt.END
        }
        connectionStatus.addView(practiceLabel)
        header.addView(connectionStatus, LinearLayout.LayoutParams(-2, -1))
        hudMessage = label("", 13f, Palette.hud).apply {
            typeface = Palette.semibold
            gravity = Gravity.CENTER
            setPadding(0, 0, dp(4), dp(8))
            maxLines = 2
            ellipsize = TextUtils.TruncateAt.END
            setAutoSizeTextTypeUniformWithConfiguration(11, 13, 1, TypedValue.COMPLEX_UNIT_SP)
            accessibilityLiveRegion = View.ACCESSIBILITY_LIVE_REGION_POLITE
            visibility = View.GONE
        }
        val messageRegion = FrameLayout(this).apply {
            addView(hudMessage, FrameLayout.LayoutParams(-1, -1))
        }
        header.addView(messageRegion, LinearLayout.LayoutParams(0, -1, 1f).apply { marginStart = dp(4) })
        headerActions = LinearLayout(this).apply { gravity = Gravity.CENTER_VERTICAL }
        header.addView(headerActions, LinearLayout.LayoutParams(-2, -1))
        fun addAction(action: View, width: Int = dp(48)) {
            headerActions.addView(action, LinearLayout.LayoutParams(width, dp(48)).apply {
                marginStart = dp(4)
            })
        }
        connectionButton = button(getString(R.string.cockpit_connect)) { showConnection() }.apply {
            minWidth = dp(48)
            maxWidth = dp(128)
            setSingleLine()
            ellipsize = TextUtils.TruncateAt.END
            compoundDrawablePadding = dp(8)
            textSize = 14f
            typeface = Palette.semibold
        }
        addAction(connectionButton, ViewGroup.LayoutParams.WRAP_CONTENT)
        centerButton = headerIconButton { centerGyro() }.apply {
            setImageResource(R.drawable.ic_cockpit_center)
            setHeaderActionLabel(R.string.cockpit_recenter)
        }
        pauseButton = headerIconButton { link.tapGameButton(this) }.apply {
            setImageResource(R.drawable.ic_cockpit_pause)
            setHeaderActionLabel(R.string.cockpit_game_button)
        }
        addAction(centerButton)
        addAction(pauseButton)
        addAction(headerIconButton { showControlCenter() }.apply {
            setImageResource(R.drawable.ic_cockpit_settings)
            setHeaderActionLabel(R.string.control_center)
        })
        root.addView(header, LinearLayout.LayoutParams(-1, dp(48)))
        pad = ControllerView(this, engine, { gyro.calibrated },
            pedalDisplay = pedalDisplay, showPedalHints = firstLaunch,
            onCancel = { cause ->
                if (!cancelingSettingsTouches || cause != PauseCause.TOUCH_CANCELLED) {
                    onControlCancelled(cause)
                }
            },
            onDelayedInput = link::suspendStaleTouch, latency = latency,
            freshness = if (BuildConfig.MINIMAL_DIAGNOSTICS) null else link.freshness.touch,
            surfaceAvailabilityChanged = ::surfaceAvailabilityChanged,
            onInputChanged = {
                if (inputAvailable && link.view.connected) publishInput(PublicationSource.TOUCH, render = false) else null
            }).apply {
            neutralHapticSettings=hapticPreferences.load()
            setThrottleDirection(this@MainActivity.engine.throttleDirection)
        }
        root.addView(pad, LinearLayout.LayoutParams(-1, 0, 1f).apply {
            topMargin = dp(2)
            bottomMargin = dp(22) // Reserve the former readout row outside the touch surface.
        })
        cockpitRoot = root
        handbrakeSettings = HandbrakeSettings.load(prefs)
        setProfile(DrivingProfile.load(prefs))
        cockpitHost = FrameLayout(this).apply { addView(root, FrameLayout.LayoutParams(-1, -1)) }
        ViewCompat.setOnApplyWindowInsetsListener(cockpitHost) { _, insets ->
            val safe = insets.getInsets(WindowInsetsCompat.Type.systemBars() or WindowInsetsCompat.Type.displayCutout() or
                WindowInsetsCompat.Type.systemGestures() or WindowInsetsCompat.Type.mandatorySystemGestures())
            // Racing keeps its original clearance. Simulation ignores gesture-only insets at the bottom.
            // Only an obscuring bar or cutout needs clearance for the Simulation labels.
            val edges = insets.getInsets(WindowInsetsCompat.Type.displayCutout() or
                WindowInsetsCompat.Type.systemGestures() or WindowInsetsCompat.Type.mandatorySystemGestures())
            racingClearance = edges.top + edges.bottom
            bottomObstruction = insets.getInsets(WindowInsetsCompat.Type.navigationBars() or
                WindowInsetsCompat.Type.displayCutout()).bottom
            applyCockpitEdges(edges.left + sideGutter, edges.right + sideGutter)
            controlCenter?.setPadding(safe.left, safe.top, safe.right, safe.bottom)
            connectionHub?.setPadding(safe.left, safe.top, safe.right, safe.bottom)
            insets
        }
        setContentView(cockpitHost)
        refreshReadout()
    }

    private fun applyCockpitEdges(left: Int, right: Int) {
        val strip = truckStrip
        cockpitRoot.setPadding(left, 0, right, if (strip == null && pad.handbrake == null) racingClearance else 0)
        pad.bottomObstruction = bottomObstruction
        strip?.avoidNavigationBar(bottomObstruction)
    }

    private fun setProfile(next: DrivingProfile) {
        pad.handbrake?.cancel()
        truckStrip?.let {
            it.cancelTouches()
            cockpitRoot.removeView(it)
        }
        truckStrip = null
        profile = next
        val compact = resources.configuration.run { screenWidthDp < 720 || screenHeightDp < 330 }
        if (next == DrivingProfile.TRUCK) {
            truckStrip = TruckStrip(this, compact, { key, gesture -> link.digitalTarget(this, key, gesture) },
                { link.changeTruckPage(this) }).also {
                cockpitRoot.addView(it, LinearLayout.LayoutParams(-1, it.buttonHeight))
            }
        }
        configureHandbrake()
    }

    private fun configureHandbrake() {
        val supported = !link.view.connected || link.supportsDigitalButtons
        pad.handbrake = if (profile == DrivingProfile.STANDARD && handbrakeSettings.show && supported)
            RacingHandbrake(handbrakeSettings, { link.digitalOwner(this) }, pad::setHandbrakeVibration) else null
        val compact = resources.configuration.run { screenWidthDp < 720 || screenHeightDp < 330 }
        pad.layoutParams = (pad.layoutParams as LinearLayout.LayoutParams).apply {
            bottomMargin = when {
                truckStrip != null -> dp(if (compact) 3 else 4)
                pad.handbrake != null -> 0
                else -> dp(22)
            }
        }
        applyCockpitEdges(cockpitRoot.paddingLeft, cockpitRoot.paddingRight)
        if (resumed) link.useDigital(this, digitalCockpit)
    }

    private fun changeMode(mode: DrivingMode) {
        link.prepareControls(PauseCause.MODE_CHANGED); if (link.view.connected) engine.setPaused(true)
        pad.handbrake?.cancel()
        PhoneConnection.mode = mode
        inputBoundary(InputBoundary.MODE, mode.ordinal.toLong())
        engine.setMode(mode)
        gyro.reset(GyroCalibrationReason.MODE_CHANGE)
        recordCalibration()
        updateSensorSubscription(); refreshReadout(); pad.publishRenderState()
    }
    private fun centerGyro() {
        updateGyroDisplay()
        pad.cancelNeutralHaptics()
        link.prepareControls(PauseCause.CENTER_CHANGED); if (link.view.connected) engine.setPaused(true)
        engine.releaseAll()
        lastGyroSample = null
        val rotation = gyroDisplayRotation
        val sample = motionInput?.latest?.takeIf { it.timestamp >= maxOf(inputAvailableSinceNs, gyroPoseSinceNs) }
        val success = if (rotation != null) gyro.center(sample, SystemClock.elapsedRealtimeNanos(), rotation)
            else { gyro.reset(GyroCalibrationReason.CENTER_REJECTED); false }
        // Center changes the reference. Only a steering evaluation can establish readiness.
        engine.gyroSteering = 0f
        engine.gyroReady = false
        recordCalibration()
        inputBoundary(InputBoundary.CALIBRATION, if (success) 1 else 0)
        if (success) {
            cockpitHud.centered(SystemClock.uptimeMillis())
            centerButton.performHapticFeedback(HapticFeedbackConstants.KEYBOARD_TAP)
        }
        else cockpitHud.centerFailed(SystemClock.uptimeMillis())
        refreshReadout()
    }
    private fun updateGyroDisplay() {
        val rotation = window.decorView.display?.rotation ?: return
        val changed = gyroDisplayRotation != null && gyroDisplayRotation != rotation
        gyroDisplayRotation = rotation
        val invalidated = gyro.invalidateForDisplayRotation(rotation)
        if (changed || invalidated) gyroPoseSinceNs = SystemClock.elapsedRealtimeNanos()
        if (!invalidated) return
        recordCalibration()
        inputBoundary(InputBoundary.CALIBRATION, 0)
        // Sensor coordinates stay fixed to the device when Android reverses the display.
        link.prepareControls(PauseCause.GYRO_DISPLAY_ROTATION)
        if (link.view.connected) engine.setPaused(true)
        engine.releaseAll()
        engine.gyroSteering = 0f
        engine.gyroReady = false
        lastGyroSample = null
        refreshReadout()
    }
    private fun headerSurface(fill: Int, border: Int, sideInset: Int = 0): Drawable {
        val face = GradientDrawable().apply {
            cornerRadius = dp(10).toFloat()
            setColor(fill)
            setStroke(dp(1), border)
        }
        // A 36 dp face sits near the safe top edge inside a full 48 dp target.
        return InsetDrawable(RippleDrawable(ColorStateList.valueOf(Palette.headerRipple), face, null),
            sideInset, dp(2), sideInset, dp(10))
    }

    private fun headerIconButton(click: () -> Unit) = ImageButton(this).apply {
        background = headerSurface(Palette.header, Palette.headerBorder)
        setPadding(0, 0, 0, dp(8))
        scaleType = ImageView.ScaleType.CENTER
        setOnClickListener { click() }
    }

    private fun ImageButton.setHeaderActionLabel(label: Int) {
        contentDescription = getString(label)
        tooltipText = contentDescription
    }

    private fun updateGameButton(connection: LinkView) {
        val enabled = inputAvailable && link.canSendGameButton()
        pauseButton.visibility = if (connection.connected) View.VISIBLE else View.GONE
        pauseButton.isEnabled = enabled
        pauseButton.alpha = if (enabled) 1f else .45f
        val label = when {
            connection.connected && !link.supportsGameButton -> R.string.cockpit_game_button_needs_update
            !enabled -> R.string.cockpit_game_button_waiting
            else -> R.string.cockpit_game_button
        }
        val description = getString(label)
        if (pauseButton.contentDescription != description) pauseButton.setHeaderActionLabel(label)
    }

    private fun connectionBadgeLabel(badge: Badge) = getString(when (badge) {
            Badge.OFFLINE, Badge.LINK_ISSUE -> R.string.cockpit_connect
            Badge.CONNECTING -> R.string.cockpit_connecting
            Badge.VERIFYING -> R.string.cockpit_verifying
            Badge.AWAITING_PC -> R.string.cockpit_awaiting_pc
            Badge.SYNCING -> R.string.cockpit_syncing
            Badge.CONNECTED -> R.string.cockpit_connected
            Badge.DRY_RUN -> R.string.cockpit_dry_run
            Badge.RECOVERING -> R.string.cockpit_recovering
            Badge.FEEDBACK_DELAYED -> R.string.cockpit_feedback_lag
    })
    // Animate only the foreground. SurfaceView alpha support varies with Android version.
    private val padShade = android.graphics.drawable.ColorDrawable(Palette.asphalt).apply { alpha = 0 }
    private var shadeAnimation: android.animation.ObjectAnimator? = null
    private var dimmed = false

    private fun TextView.showOfflineIcon(offline: Boolean) {
        if (offline) {
            if (compoundDrawablesRelative[0] == null) {
                compoundDrawablePadding = dp(5)
                setCompoundDrawablesRelativeWithIntrinsicBounds(R.drawable.ic_cockpit_offline, 0, 0, 0)
            }
            compoundDrawableTintList = ColorStateList.valueOf(currentTextColor)
        } else setCompoundDrawablesRelative(null, null, null, null)
    }

    private fun showConnectionBadge(badge: Badge) {
        if (connectionButton.tag == badge) return
        connectionButton.tag = badge
        val dim = when (badge) {
            Badge.OFFLINE, Badge.LINK_ISSUE, Badge.CONNECTED, Badge.DRY_RUN, Badge.FEEDBACK_DELAYED -> false
            else -> true
        }
        if (dimmed != dim) {
            dimmed = dim
            shadeAnimation?.cancel()
            pad.foreground = padShade
            shadeAnimation = android.animation.ObjectAnimator.ofInt(padShade, "alpha", padShade.alpha,
                if (dim) 153 else 0).apply {
                duration = 200
                addListener(object : android.animation.AnimatorListenerAdapter() {
                    override fun onAnimationEnd(animation: android.animation.Animator) {
                        if (!dimmed) pad.foreground = null
                    }
                })
                start()
            }
        }
        val label = connectionBadgeLabel(badge)
        val primary = badge == Badge.OFFLINE || badge == Badge.LINK_ISSUE
        val destination = if (primary) headerActions else connectionStatus
        if (connectionButton.parent != destination) {
            (connectionButton.parent as LinearLayout).removeView(connectionButton)
            destination.addView(connectionButton, 0, LinearLayout.LayoutParams(-2, dp(48)).apply {
                if (primary) marginStart = dp(4)
            })
        }
        val healthy = badge == Badge.CONNECTED
        val warning = badge == Badge.RECOVERING || badge == Badge.FEEDBACK_DELAYED
        val (ink, fill, border) = when {
            primary -> Triple(Palette.accentInk, Palette.accent, Palette.accent)
            healthy -> Triple(Palette.hubAvailabilityGreen, Palette.healthyFill, Palette.healthyBorder)
            warning -> Triple(Palette.warning, Palette.warnFill, Palette.warnBorder)
            else -> Triple(Palette.pending, Palette.pendingFill, Palette.pendingBorder)
        }
        val icon = if (primary) {
            requireNotNull(getDrawable(R.drawable.ic_cockpit_wifi)).mutate().apply {
                setTint(ink)
                setBounds(0, 0, intrinsicWidth, intrinsicHeight)
            }
        } else GradientDrawable().apply {
            shape = GradientDrawable.OVAL
            setColor(ink)
            setBounds(0, 0, dp(7), dp(7))
        }
        connectionButton.apply {
            text = label
            setTextColor(ink)
            setCompoundDrawablesRelative(icon, null, null, null)
            background = headerSurface(fill, border)
            setPadding(dp(12), 0, dp(12), dp(8))
            contentDescription = if (primary) null else getString(R.string.cockpit_connection_options, label)
        }
        val issue = badge == Badge.LINK_ISSUE
        practiceLabel.text = getString(if (issue) R.string.cockpit_offline_link_issue else R.string.cockpit_offline_practice)
        practiceLabel.setTextColor(if (issue) Palette.warning else Palette.practice)
        if (primary) practiceLabel.showOfflineIcon(true)
        practiceLabel.visibility = if (primary) View.VISIBLE else View.GONE
    }
    private var lastReadoutPresentation: ConnectionPolicy.Presentation? = null

    private fun refreshReadout() {
        syncInputPulse()
        val status=link.cockpitConnection()
        val connection=status.view
        val presentation = ConnectionPolicy.present(connection, status.feedbackFresh, status.disconnecting, lastReadoutPresentation)
        lastReadoutPresentation = presentation
        connectionHub?.update(connection)
        val badgeChanged = connectionButton.tag != presentation.badge
        showConnectionBadge(presentation.badge)
        val gyroMode = engine.mode == DrivingMode.GYRO
        val sensorAvailable = sensor != null
        val centerVisibility = if (gyroMode && sensorAvailable) View.VISIBLE else View.GONE
        if (centerButton.visibility != centerVisibility) centerButton.visibility = centerVisibility
        val gyroReady = !gyroMode || gyro.calibrated
        updateGameButton(connection)
        val visible = controlCenter == null && connectionHub == null
        if (profile == DrivingProfile.STANDARD && handbrakeSettings.show &&
            (pad.handbrake != null) != (!connection.connected || link.supportsDigitalButtons)) configureHandbrake()
        pad.handbrake?.let { brake ->
            val held = brake.held
            brake.update(connection.offlinePractice, visible && inputAvailable && !status.disconnecting &&
                (connection.offlinePractice || connection.phase == DrivePhase.DRIVING && connection.armed))
            if (brake.held && brake.settings.vibration == HandbrakeVibration.CONTINUOUS) pad.confirmHandbrakeVibration()
            if (held && !brake.held) pad.publishRenderState()
        }
        truckStrip?.update(connection, link.supportsDigitalButtons, visible && inputAvailable && !status.disconnecting)
        val notice = cockpitHud.select(connection, presentation, status.pauseReason,
            gyroMode, sensorAvailable, gyro.calibrated, engine.throttleNeedsNeutral(),
            SystemClock.uptimeMillis(), cockpitVisible = visible, activationBlock = status.activationBlock(), gyroNeedsUpright = gyro.needsUpright)
        val text = notice?.text.orEmpty()
        refreshPanelConnection?.invoke(connection, presentation.badge, notice?.text ?: presentation.message)
        val textChanged = hudMessage.text != text
        if (textChanged) hudMessage.text = text
        val ink = if (notice?.warning == true) Palette.warning else Palette.hud
        val inkChanged = hudMessage.currentTextColor != ink
        if (inkChanged) hudMessage.setTextColor(ink)
        val visibility = if (notice == null) View.GONE else View.VISIBLE
        val visibilityChanged = hudMessage.visibility != visibility
        if (visibilityChanged) hudMessage.visibility = visibility
        if (BuildConfig.MINIMAL_DIAGNOSTICS) {
            val warning = notice?.takeIf { resumed && visible && it.warning }?.state
            latency.active?.connectionWarning(warning, link.diagnosticSession, inputTimeUs())
        } else latency.active?.warning(resumed && visible && notice?.state == HudState.FEEDBACK_DELAY,
            link.diagnosticSession, inputTimeUs())
        if (BuildConfig.HUD_RECORDER) AndroidFlight.hud.rendered(status, notice?.state ?: HudState.HIDDEN,
            gyroReady, resumed, visible, badgeChanged || textChanged || inkChanged || visibilityChanged,
            textChanged = textChanged)
        if (resumed) readoutSchedule.schedule()
    }
    private fun setIfChanged(view: TextView,value: String) { if(view.text!=value) view.text=value }
    private var connectionHub: ConnectionHub? = null
    private var hubBack: OnBackInvokedCallback? = null
    private fun showConnection() {
        if (connectionHub != null) return
        controlCenter?.dismiss()
        releaseTouchesForSettings()
        val previous = cockpitRoot.importantForAccessibility
        val focusability = cockpitRoot.descendantFocusability
        val previousFocus = currentFocus
        val hub = ConnectionHub(this, link, { pin, transport, route -> beginConnection { reconnectSaved(pin, transport, route) } }, { action ->
            if (action == ConnectionMenuAction.SCAN || action == ConnectionMenuAction.PASTE) connectionHub?.dismiss()
            runConnectionAction(action)
        }, { value -> pair(value) })
        connectionHub = hub
        inputBoundary(InputBoundary.OVERLAY, 1, 1)
        cockpitRoot.importantForAccessibility = View.IMPORTANT_FOR_ACCESSIBILITY_NO_HIDE_DESCENDANTS
        cockpitRoot.descendantFocusability = ViewGroup.FOCUS_BLOCK_DESCENDANTS
        fun updatePadBounds() {
            val x = cockpitRoot.left + pad.left
            val y = cockpitRoot.top + pad.top
            hub.setPadBounds(if (pad.width > 0 && pad.height > 0)
                ConnectionSheetGeometry.Pads(x, y, x + pad.width) else null)
        }
        val padLayout = View.OnLayoutChangeListener { _, _, _, _, _, _, _, _, _ -> updatePadBounds() }
        pad.addOnLayoutChangeListener(padLayout)
        updatePadBounds()
        hub.onDismiss = {
            pad.removeOnLayoutChangeListener(padLayout)
            cockpitHost.removeView(hub); connectionHub = null
            inputBoundary(InputBoundary.OVERLAY, 1, 0)
            cockpitRoot.importantForAccessibility = previous
            cockpitRoot.descendantFocusability = focusability
            previousFocus?.requestFocus()
            if (Build.VERSION.SDK_INT >= 33) hubBack?.let(onBackInvokedDispatcher::unregisterOnBackInvokedCallback)
            hubBack = null
            refreshReadout()
        }
        val safe = ViewCompat.getRootWindowInsets(cockpitHost)?.getInsets(
            WindowInsetsCompat.Type.systemBars() or WindowInsetsCompat.Type.displayCutout() or
                WindowInsetsCompat.Type.systemGestures() or WindowInsetsCompat.Type.mandatorySystemGestures()
        )
        if (safe != null) hub.setPadding(safe.left, safe.top, safe.right, safe.bottom)
        cockpitHost.addView(hub, FrameLayout.LayoutParams(-1, -1))
        if (Build.VERSION.SDK_INT >= 33) {
            hubBack = OnBackInvokedCallback { hub.goBack() }.also {
                onBackInvokedDispatcher.registerOnBackInvokedCallback(OnBackInvokedDispatcher.PRIORITY_DEFAULT, it)
            }
        }
        hub.update(link.view)
    }
    private fun runConnectionAction(action: ConnectionMenuAction) {
        val connection = link.view
        when (action) {
            ConnectionMenuAction.RECONNECT -> reconnectSavedPc()
            ConnectionMenuAction.ADDRESS -> {
                if (!connection.offlinePractice || !link.canReconnect) return
                val field = EditText(this).apply {
                    setText(link.rememberedAddress)
                    inputType = android.text.InputType.TYPE_CLASS_PHONE
                    hint = "PC Wi-Fi IPv4 address"
                }
                val dialog = AlertDialog.Builder(this).setTitle(getString(R.string.connection_address)).setView(field)
                    .setPositiveButton("Reconnect", null).setNegativeButton("Cancel", null).create()
                dialog.setOnShowListener {
                    dialog.getButton(AlertDialog.BUTTON_POSITIVE).setOnClickListener {
                        try {
                            val address = field.text.toString().trim()
                            require(Ipv4.number(address) != null)
                            beginConnection { reconnectAt(address) }
                            dialog.dismiss()
                        }
                        catch (_: IllegalArgumentException) {
                            field.error = "Enter the PC's local IPv4 address"
                            refreshReadout()
                        }
                    }
                }
                dialog.show()
            }
            ConnectionMenuAction.FORGET -> {
                if (!connection.offlinePractice) return
                try { link.forgetPc() }
                catch (_: Exception) {
                    AlertDialog.Builder(this).setMessage("Could not remove saved PC securely. Please retry.")
                        .setPositiveButton("OK", null).show()
                }
                refreshReadout()
            }
            ConnectionMenuAction.SCAN -> {
                if (!connection.offlinePractice) return
                @Suppress("DEPRECATION")
                startActivityForResult(Intent(this,PairScannerActivity::class.java),71)
            }
            ConnectionMenuAction.PASTE -> {
                if (!connection.offlinePractice) return
                val field=EditText(this).apply { hint="drivebench://pair?…"; setSingleLine(false) }
                AlertDialog.Builder(this).setTitle("Paste from your PC pairing window").setView(field)
                    .setPositiveButton("Connect") { _,_ -> pair(field.text.toString()) }.setNegativeButton("Cancel",null).show()
            }
            ConnectionMenuAction.DISCONNECT, ConnectionMenuAction.CANCEL -> {
                link.disconnectAfterRelease()
                refreshReadout()
            }
            ConnectionMenuAction.DETAILS -> showConnectionReport(R.string.connection_details)
        }
    }
    private fun showConnectionReport(title: Int) {
        val report = link.connectionReport(engine.contactResets) +
            if (title == R.string.control_center_report) "\nPedal vibration: ${pad.neutralVibrationStatus}" else ""
        fun copyReport() {
            val clipboard = getSystemService(Context.CLIPBOARD_SERVICE) as android.content.ClipboardManager
            clipboard.setPrimaryClip(android.content.ClipData.newPlainText("DriveBench connection", report))
        }
        val panel = controlCenter
        if (panel == null) {
            val dialog = AlertDialog.Builder(this).setTitle(title).setMessage(report)
                .setPositiveButton(R.string.control_center_copy) { _, _ -> copyReport() }
            if (BuildConfig.FLIGHT_RECORDER || BuildConfig.HUD_RECORDER)
                dialog.setNeutralButton("Export Diagnostics") { _, _ -> AndroidFlight.share(this, link.connectionExport()) }
            dialog.setNegativeButton("Close", null).show()
        } else {
            val export: (() -> Unit)? = if (BuildConfig.FLIGHT_RECORDER || BuildConfig.HUD_RECORDER) ({ AndroidFlight.share(this, link.connectionExport()) }) else null
            panel.showReport(getString(title), report, ::copyReport, export)
        }
    }
    internal fun reconnectSavedPc() = showConnection()

    internal fun pair(text: String) {
        try {
            val info = link.parseInvitation(text)
            beginConnection { connectInvitation(info) }
        }
        catch (_: Exception) {
            cockpitHud.pairingRejected(SystemClock.uptimeMillis())
            refreshReadout()
        }
    }
    private fun beginConnection(connect: PhoneLink.() -> Unit) {
        if (!link.view.offlinePractice) return
        if (!resumed) {
            pendingVisibleConnection = connect
            return
        }
        pad.cancelNeutralHaptics()
        engine.setPaused(true)
        engine.gyroSteering = 0f
        engine.gyroReady = false
        gyro.reset(GyroCalibrationReason.CONNECTION)
        recordCalibration()
        motionInput?.clear()
        if (PhoneConnection.start(this, connect)) requestConnectionNotifications()
        pad.publishRenderState()
        refreshReadout()
    }
    private fun requestConnectionNotifications() {
        if (Build.VERSION.SDK_INT < 33 ||
            checkSelfPermission(android.Manifest.permission.POST_NOTIFICATIONS) == PackageManager.PERMISSION_GRANTED ||
            prefs.getBoolean("connection_notification_permission_requested", false)) return
        prefs.edit { putBoolean("connection_notification_permission_requested", true) }
        requestPermissions(arrayOf(android.Manifest.permission.POST_NOTIFICATIONS), 73)
    }

    @Deprecated("Activity result bridge for the isolated scanner")
    override fun onActivityResult(requestCode: Int,resultCode: Int,data: Intent?) {
        super.onActivityResult(requestCode,resultCode,data)
        if(requestCode==71 && resultCode==RESULT_OK) data?.getStringExtra("pairing")?.let { pair(it) }
        if (requestCode == 72 && resultCode == RESULT_OK) {
            val uri = data?.data ?: return
            val run = stoppedLatency ?: return
            Thread({
                val saved = runCatching {
                    checkNotNull(contentResolver.openOutputStream(uri)).bufferedWriter().use(run::write)
                }.isSuccess
                runOnUiThread {
                    Toast.makeText(this, if (saved) R.string.latency_saved else R.string.latency_save_failed,
                        Toast.LENGTH_SHORT).show()
                }
            }, "DriveBenchLatencyExport").start()
        }
    }
    @Suppress("DEPRECATION") // Native document picker through the existing Activity result bridge.
    private fun exportLatency() {
        startActivityForResult(Intent(Intent.ACTION_CREATE_DOCUMENT).apply {
            addCategory(Intent.CATEGORY_OPENABLE)
            type = "text/csv"
            putExtra(Intent.EXTRA_TITLE, if (BuildConfig.MINIMAL_DIAGNOSTICS) "drivebench-latency-android-minimal.csv" else "drivebench-latency-android.csv")
        }, 72)
    }
    private fun showControlCenter() {
        if (controlCenter != null) return
        releaseTouchesForSettings()

        var afterClose: (() -> Unit)? = null
        fun closeThen(action: () -> Unit) {
            afterClose = action
            controlCenter?.dismiss()
        }

        var closeHapticSettings: (() -> Unit)? = null
        var showPedalMode: (() -> Unit)? = null
        var steeringTravel: LinearLayout? = null
        var gyroPedalTravel: LinearLayout? = null
        val travel = lazy(LazyThreadSafetyMode.NONE) {
            settingSlider(getString(R.string.control_center_travel_distance),40,120,engine.travel.toInt()," dp", DEFAULT_TRAVEL_DP) {
                engine.travel=it.toFloat()
            }
        }
        fun placeTravel() {
            steeringTravel?.visibility = if (engine.mode == DrivingMode.TOUCH) View.VISIBLE else View.GONE
            val target = if (engine.mode == DrivingMode.TOUCH) steeringTravel else gyroPedalTravel
            if (target == null && !travel.isInitialized()) return
            val slider = travel.value
            if (slider.parent != target) {
                (slider.parent as? LinearLayout)?.removeView(slider)
                target?.addView(slider)
            }
        }

        val context = this@MainActivity
        fun buildControls(controls: LinearLayout) = sequence<Unit> {
            val modes = settingsOptions(
                getString(R.string.control_center_touch_steering),
                getString(R.string.control_center_gyro_steering)
            )
            var styleGyro: (() -> Unit)? = null
            val modeValues = listOf(DrivingMode.TOUCH, DrivingMode.GYRO)
            modes.check(modes.getChildAt(modeValues.indexOf(engine.mode)).id)
            modeValues.forEachIndexed { index, mode ->
                modes.getChildAt(index).setOnClickListener {
                    changeMode(mode)
                    styleGyro?.invoke()
                    showPedalMode?.invoke()
                    placeTravel()
                }
            }
            val steeringMode = settingsGroup(controls, R.string.control_center_steering_mode)
            steeringMode.addView(modes)
            yield(Unit)

            steeringTravel = settingsGroup(controls, R.string.control_center_steering_travel).apply {
                addReset { travel.value.reset() }
            }
            placeTravel()
            yield(Unit)

            val gyroTuning = settingsGroup(controls, R.string.control_center_gyro_tuning)
            val fullTurn = settingSlider("Gyro full turn", 15, 60, gyro.fullTurnDegrees.toInt(), "°", DEFAULT_GYRO_ANGLE) {
                gyro.fullTurnDegrees = it.toDouble()
            }
            gyroTuning.addView(fullTurn)
            styleGyro = {
                gyroTuning.visibility = if (engine.mode == DrivingMode.TOUCH) View.GONE else View.VISIBLE
            }
            styleGyro?.invoke()
            yield(Unit)

            val invertGyro = Switch(context).apply {
                text = "Invert gyro steering"
                isChecked = gyro.inverted
                ControlCenterStyle.toggle(this)
                setOnCheckedChangeListener { _, checked -> gyro.inverted=checked }
            }
            gyroTuning.addView(invertGyro)
            gyroTuning.addReset {
                fullTurn.reset()
                invertGyro.isChecked = DEFAULT_GYRO_INVERTED
            }
            LinearLayout(context).apply {
                orientation = LinearLayout.VERTICAL
                addView(settingsNote(if (sensor == null) R.string.control_center_center_unavailable
                    else R.string.control_center_center_hint))
                addView(ControlCenterStyle.button(context, getString(R.string.control_center_center)) {
                    closeThen { centerGyro() }
                }.apply { isEnabled = sensor != null }, settingsActionLayout())
            }.also { gyroTuning.addView(it) }
            steeringMode.addView(settingsNote(R.string.control_center_steering_help))
        }

        var diagram: PedalGestureDiagram? = null
        var directionHint: TextView? = null
        fun buildPedals(pedals: LinearLayout) = sequence<Unit> {
            val gyroPedals = settingsGroup(pedals, R.string.control_center_gyro_pedal_travel)
            gyroPedals.addView(settingsNote(R.string.control_center_gyro_pedals))
            gyroPedals.addReset { travel.value.reset() }
            gyroPedalTravel = gyroPedals
            fun fillGroup(parent: LinearLayout, throttle: PedalFill, brake: PedalFill) =
                settingsGroup(parent, R.string.pedal_fill).apply {
                    addView(settingsNote(R.string.pedal_fill_note))
                    for (fill in listOf(throttle, brake)) {
                        addView(Switch(context).apply {
                            setText(fill.label)
                            ControlCenterStyle.toggle(this)
                            isChecked = fill in pedalDisplay.inverted
                            setOnCheckedChangeListener { _, checked -> pedalDisplay.setInverted(fill, checked) }
                        })
                    }
                }
            val gyroFill = fillGroup(pedals, PedalFill.GYRO_THROTTLE, PedalFill.GYRO_BRAKE)
            val adaptive = LinearLayout(context).apply { orientation = LinearLayout.VERTICAL }
            pedals.addView(adaptive)
            showPedalMode = {
                val touch = engine.mode == DrivingMode.TOUCH
                adaptive.visibility = if (touch) View.VISIBLE else View.GONE
                gyroPedals.visibility = if (touch) View.GONE else View.VISIBLE
                gyroFill.visibility = gyroPedals.visibility
            }
            showPedalMode?.invoke()
            placeTravel()
            val acceleration = settingsGroup(adaptive, R.string.throttle_direction_title)
            addThrottleDirectionSetting(acceleration) { direction ->
                diagram?.direction = direction
                directionHint?.setText(pedalDirectionHint(direction))
            }
            yield(Unit)

            val pedalCalibration = settingsGroup(adaptive, R.string.control_center_pedal_calibration)
            val defaults = AdaptivePedalSettings()
            val pedalTravel = settingSlider("Pedal travel",70,170,engine.pedalSettings.travelDp.toInt()," dp", defaults.travelDp.toInt()) {
                engine.pedalSettings=engine.pedalSettings.copy(travelDp=it.toFloat())
            }
            pedalCalibration.addView(pedalTravel)
            yield(Unit)

            pedalCalibration.addView(ControlCenterStyle.divider(context), LinearLayout.LayoutParams(-1, dp(1)))
            val brakeCrossover = settingSlider("Brake crossover",15,65,engine.pedalSettings.crossoverDp.toInt()," dp", defaults.crossoverDp.toInt()) {
                engine.pedalSettings=engine.pedalSettings.copy(crossoverDp=it.toFloat())
            }
            pedalCalibration.addView(brakeCrossover)
            yield(Unit)

            pedalCalibration.addView(ControlCenterStyle.divider(context), LinearLayout.LayoutParams(-1, dp(1)))
            val pedalResponse = settingSlider("Pedal response",10,20,(engine.pedalSettings.exponent*10).roundToInt(),"",
                (defaults.exponent * 10).roundToInt(), format={ "%.1f×".format(it/10f) }) {
                engine.pedalSettings=engine.pedalSettings.copy(exponent=it/10f)
            }
            pedalCalibration.addView(pedalResponse)
            pedalCalibration.addReset {
                pedalTravel.reset()
                brakeCrossover.reset()
                pedalResponse.reset()
            }
            yield(Unit)

            fillGroup(adaptive, PedalFill.TOUCH_THROTTLE, PedalFill.TOUCH_BRAKE)
            yield(Unit)

            val vibration = ControlCenterGroup(context, getString(R.string.control_center_pedal_haptics))
            closeHapticSettings = addNeutralHapticSettings(vibration)
            pedals.addView(vibration, settingsGroupLayout())
        }

        fun buildConnection(connection: LinearLayout) = sequence<Unit> {
            val linkPanel = settingsGroup(connection, R.string.control_center_connection_status)
            val connectionStatus = ControlCenterStyle.label(context, "")
            val connectionReason = ControlCenterStyle.note(context, "")
            linkPanel.addView(connectionStatus)
            linkPanel.addView(connectionReason)
            val nearbyPanel = settingsGroup(connection, R.string.discovery_title)
            val nearby = PcDiscoveryView(context, link) { pc ->
                if (link.view.offlinePractice) closeThen { beginConnection { reconnectWifi(pc) } }
            }.apply { available = link.view.offlinePractice }
            nearbyPanel.addView(nearby)
            yield(Unit)
            val pairingPanel = settingsGroup(connection, R.string.control_center_pair_pc)
            val actionButtons = mutableMapOf<ConnectionMenuAction, Button>()
            val refresh: (LinkView, Badge, String) -> Unit = { view, badge, reason ->
                val status = when (badge) {
                    Badge.OFFLINE -> getString(R.string.cockpit_offline_practice)
                    Badge.LINK_ISSUE -> getString(R.string.cockpit_offline_link_issue)
                    else -> connectionBadgeLabel(badge)
                }
                val statusInk = when (badge) {
                    Badge.CONNECTED -> Palette.hubAvailabilityGreen
                    Badge.LINK_ISSUE, Badge.RECOVERING, Badge.FEEDBACK_DELAYED -> Palette.warning
                    else -> Palette.text
                }
                if (connectionStatus.currentTextColor != statusInk) connectionStatus.setTextColor(statusInk)
                if (connectionStatus.text != status) {
                    connectionStatus.text = status
                    connectionStatus.showOfflineIcon(badge == Badge.OFFLINE || badge == Badge.LINK_ISSUE)
                }
                setIfChanged(connectionReason, reason)
                nearby.available = view.offlinePractice
                nearbyPanel.visibility = if (view.offlinePractice) View.VISIBLE else View.GONE
                val available = ConnectionMenuAction.available(view, link.canReconnect)
                pairingPanel.visibility = if (ConnectionMenuAction.SCAN in available) View.VISIBLE else View.GONE
                actionButtons.forEach { (action, button) ->
                    button.visibility = if (action in available) View.VISIBLE else View.GONE
                }
            }
            fun refreshConnection() {
                val status = link.cockpitConnection()
                refresh(status.view, ConnectionPolicy.present(
                    status.view, status.feedbackFresh, status.disconnecting
                ).badge, status.view.reason)
            }
            refreshPanelConnection = refresh
            refreshConnection()
            yield(Unit)

            for (actions in ConnectionMenuAction.entries.chunked(2)) {
                for (action in actions) {
                    val button = ControlCenterStyle.button(context, getString(action.label),
                        primary = action == ConnectionMenuAction.SCAN,
                        danger = action == ConnectionMenuAction.DISCONNECT) {
                        if (action in ConnectionMenuAction.available(link.view, link.canReconnect)) {
                            when (action) {
                                ConnectionMenuAction.RECONNECT, ConnectionMenuAction.SCAN, ConnectionMenuAction.PASTE,
                                ConnectionMenuAction.ADDRESS, ConnectionMenuAction.FORGET ->
                                    closeThen { runConnectionAction(action) }
                                else -> runConnectionAction(action)
                            }
                        }
                    }
                    actionButtons[action] = button
                    when (action) {
                        ConnectionMenuAction.RECONNECT, ConnectionMenuAction.ADDRESS, ConnectionMenuAction.FORGET ->
                            pairingPanel.addView(button, settingsActionLayout())
                        ConnectionMenuAction.SCAN -> Unit // Scan and Paste attach together as one adaptive row.
                        ConnectionMenuAction.PASTE -> pairingPanel.addView(ControlCenterPair(context,
                            actionButtons.getValue(ConnectionMenuAction.SCAN), button))
                        else -> linkPanel.addView(button, settingsActionLayout())
                    }
                }
                refreshConnection()
                yield(Unit)
            }
        }

        fun buildAdvanced(advanced: LinearLayout) = sequence<Unit> {
            val diagnostics = settingsGroup(advanced, R.string.control_center_diagnostics)
            diagnostics.addView(settingsNote(R.string.control_center_diagnostics_description))
            diagnostics.addView(ControlCenterStyle.button(context, getString(R.string.control_center_report)) {
                showConnectionReport(R.string.control_center_report)
            }, settingsActionLayout())
            yield(Unit)

            lateinit var captureButton: Button
            val exportButton = ControlCenterStyle.button(context, getString(R.string.latency_export)) { exportLatency() }
            fun refreshLatencyButtons() {
                captureButton.setText(if (latency.active == null) R.string.latency_start else R.string.latency_stop)
                exportButton.isEnabled = stoppedLatency != null && latency.active == null
            }
            captureButton = ControlCenterStyle.button(context, getString(R.string.latency_start), primary = true) {
                if (latency.active == null) {
                    stoppedLatency = null
                    latency.start(link.connectionExport().transportReport, link.udpRate.hz, atUs = inputTimeUs())
                    describeSensor()
                    describeFallback()
                    inputBoundary(InputBoundary.MODE, engine.mode.ordinal.toLong())
                    inputBoundary(InputBoundary.INTERACTIVE, if (inputAvailable) 1 else 0)
                    inputBoundary(InputBoundary.ACTIVITY, if (resumed) 1 else 0)
                    inputBoundary(InputBoundary.OVERLAY, 2, 1)
                    inputBoundary(InputBoundary.SENSOR, if (motionInput != null) 1 else 0)
                    inputBoundary(InputBoundary.CALIBRATION, if (gyro.calibrated) 1 else 0)
                    recordCalibration()
                } else stoppedLatency = latency.stop(inputTimeUs())
                refreshLatencyButtons()
            }
            refreshLatencyButtons()
            val capturePanel = settingsGroup(advanced, R.string.control_center_latency)
            capturePanel.addView(ControlCenterPair(context, captureButton, exportButton))
            yield(Unit)

            addUdpRateSettings(settingsGroup(advanced, R.string.udp_rate_title, experimental = true))
        }

        fun buildHelp(help: LinearLayout) = sequence<Unit> {
            val gesture = settingsGroup(help, R.string.control_center_pedal_gesture)
            val gestureDiagram = PedalGestureDiagram(context).apply { direction = engine.throttleDirection }
            diagram = gestureDiagram
            val instructions = LinearLayout(context).apply {
                orientation = LinearLayout.VERTICAL
                directionHint = settingsNote(pedalDirectionHint(engine.throttleDirection)).also { addView(it) }
                addView(settingsNote(R.string.control_center_pedal_crossover_help))
            }
            gesture.addView(ControlCenterPair(context, gestureDiagram, instructions, firstWidthDp = 110))
            yield(Unit)

            val about = settingsGroup(help, R.string.control_center_about)
            about.deemphasize(true)
            about.addView(ControlCenterStyle.label(context, getString(R.string.control_center_version, BuildConfig.VERSION_NAME)))
            about.addView(settingsNote(R.string.control_center_about_description))
        }

        fun buildProfiles(parent: LinearLayout) = sequence<Unit> {
            var group: ControlCenterGroup? = null
            settingsGroup(parent, R.string.driving_profiles).addProfiles(profile) { next ->
                setProfile(next)
                next.save(prefs)
                group?.visibility = if (next == DrivingProfile.STANDARD) View.VISIBLE else View.GONE
                refreshReadout()
            }
            yield(Unit)
            val racing = settingsGroup(parent, R.string.racing_handbrake)
            group = racing
            racing.visibility = if (profile == DrivingProfile.STANDARD) View.VISIBLE else View.GONE
            fun save(value: HandbrakeSettings) {
                handbrakeSettings = value
                value.save(prefs)
                configureHandbrake()
            }
            val details = LinearLayout(context).apply { orientation = LinearLayout.VERTICAL }
            details.visibility = if (handbrakeSettings.show) View.VISIBLE else View.GONE
            racing.addView(Switch(context).apply {
                ControlCenterStyle.toggle(this)
                setText(R.string.show_handbrake)
                isChecked = handbrakeSettings.show
                setOnCheckedChangeListener { _, checked ->
                    save(handbrakeSettings.copy(show = checked))
                    details.visibility = if (checked) View.VISIBLE else View.GONE
                }
            })
            racing.addView(details)
            yield(Unit)
            details.addView(ControlCenterStyle.label(context, getString(R.string.handbrake_mapping)))
            val keys = HandbrakeSettings.keys
            val choices = settingsOptions(*keys.map { it.name }.toTypedArray())
            choices.check(choices.getChildAt(keys.indexOf(handbrakeSettings.key)).id)
            choices.setOnCheckedChangeListener { _, id ->
                val index = choices.indexOfChild(choices.findViewById(id))
                if (index in keys.indices) save(handbrakeSettings.copy(key = keys[index]))
            }
            details.addView(choices)
            yield(Unit)
            details.addView(ControlCenterStyle.label(context, getString(R.string.handbrake_vibration)))
            val vibration = settingsOptions(getString(R.string.handbrake_off),
                getString(R.string.handbrake_single), getString(R.string.handbrake_continuous))
            details.addView(vibration)
            yield(Unit)
            val strengthLabel = ControlCenterStyle.label(context, getString(R.string.haptic_intensity))
            val strength = settingsOptions(getString(R.string.haptic_light), getString(R.string.haptic_medium),
                getString(R.string.haptic_strong))
            details.addView(strengthLabel)
            details.addView(strength)
            fun showStrength() {
                strength.visibility = if (handbrakeSettings.vibration == HandbrakeVibration.OFF) View.GONE else View.VISIBLE
                strengthLabel.visibility = strength.visibility
                strength.check(strength.getChildAt(handbrakeSettings.strength.ordinal).id)
            }
            vibration.check(vibration.getChildAt(handbrakeSettings.vibration.ordinal).id)
            showStrength()
            vibration.setOnCheckedChangeListener { _, id ->
                val index = vibration.indexOfChild(vibration.findViewById(id))
                HandbrakeVibration.entries.getOrNull(index)?.let {
                    save(handbrakeSettings.copy(vibration = it))
                    showStrength()
                }
            }
            strength.setOnCheckedChangeListener { _, id ->
                val index = strength.indexOfChild(strength.findViewById(id))
                val level = HandbrakeStrength.entries.getOrNull(index) ?: return@setOnCheckedChangeListener
                if (level != handbrakeSettings.strength) {
                    val next = handbrakeSettings.withStrength(level)
                    save(next)
                    pad.previewHandbrakeStrength(next)
                }
            }
        }

        val panel = ControlCenterPanel(this, inputHandler, listOf(
            ControlCenterPanel.Section(R.string.control_center_controls, R.string.control_center_controls,
                R.drawable.ic_settings_controls, ::buildControls),
            ControlCenterPanel.Section(R.string.driving_profiles, R.string.driving_profiles,
                R.drawable.ic_settings_cockpit, ::buildProfiles),
            ControlCenterPanel.Section(R.string.control_center_pedals, R.string.control_center_pedals,
                R.drawable.ic_settings_pedals, ::buildPedals),
            ControlCenterPanel.Section(R.string.control_center_connection, R.string.control_center_connection,
                R.drawable.ic_settings_connection, ::buildConnection),
            ControlCenterPanel.Section(R.string.control_center_advanced, R.string.control_center_advanced_short,
                R.drawable.ic_settings_diagnostics, ::buildAdvanced),
            ControlCenterPanel.Section(R.string.control_center_help, R.string.control_center_help,
                R.drawable.ic_settings_help, ::buildHelp)
        ))
        val previousFocus = currentFocus
        val previousAccessibility = cockpitRoot.importantForAccessibility
        val previousFocusability = cockpitRoot.descendantFocusability
        controlCenter = panel
        requeueInputPulseForModalChange()
        inputBoundary(InputBoundary.OVERLAY, 2, 1)
        cockpitRoot.importantForAccessibility = View.IMPORTANT_FOR_ACCESSIBILITY_NO_HIDE_DESCENDANTS
        cockpitRoot.descendantFocusability = ViewGroup.FOCUS_BLOCK_DESCENDANTS
        previousFocus?.clearFocus()
        panel.onDismiss = {
            if (Build.VERSION.SDK_INT >= 33) {
                settingsBackCallback?.let(onBackInvokedDispatcher::unregisterOnBackInvokedCallback)
                settingsBackCallback = null
            }
            cockpitHost.removeView(panel)
            cockpitRoot.importantForAccessibility = previousAccessibility
            cockpitRoot.descendantFocusability = previousFocusability
            previousFocus?.requestFocus()
            closeHapticSettings?.invoke() ?: pad.cancelNeutralHaptics()
            prefs.edit().putFloat("travel",engine.travel).putFloat("angle",gyro.fullTurnDegrees.toFloat()).putBoolean("invert",gyro.inverted)
                .putFloat("adaptive_pedal_travel_dp",engine.pedalSettings.travelDp)
                .putFloat("adaptive_pedal_crossover_dp",engine.pedalSettings.crossoverDp)
                .putFloat("adaptive_pedal_curve",engine.pedalSettings.exponent).apply()
            refreshPanelConnection = null
            controlCenter = null
            requeueInputPulseForModalChange()
            inputBoundary(InputBoundary.OVERLAY, 2, 0)
            refreshReadout()
            pad.publishRenderState()
            if (resumed && !isFinishing && !isDestroyed) afterClose?.invoke()
        }
        val gutter = dp(6)
        panel.setPadding((cockpitRoot.paddingLeft - gutter).coerceAtLeast(0), cockpitRoot.paddingTop,
            (cockpitRoot.paddingRight - gutter).coerceAtLeast(0), racingClearance)
        cockpitHost.addView(panel, FrameLayout.LayoutParams(-1, -1))
        if (Build.VERSION.SDK_INT >= 33) {
            val back = OnBackInvokedCallback { panel.goBack() }
            settingsBackCallback = back
            onBackInvokedDispatcher.registerOnBackInvokedCallback(OnBackInvokedDispatcher.PRIORITY_DEFAULT, back)
        }
        refreshReadout()
        panel.enter()
    }

    private fun releaseTouchesForSettings() {
        link.withdrawForModal(this)
        pad.cancelNeutralHaptics()
        if (link.view.posturePending) link.prepareControls(PauseCause.SETTINGS)
        pad.handbrake?.cancel()
        engine.releaseAll("Control Center opened")
        // Clear Android's existing touch targets before the modal takes over.
        val now = SystemClock.uptimeMillis()
        val cancel = MotionEvent.obtain(now, now, MotionEvent.ACTION_CANCEL, 0f, 0f, 0)
        cancelingSettingsTouches = true
        try {
            super.dispatchTouchEvent(cancel)
        } finally {
            cancel.recycle()
            cancelingSettingsTouches = false
        }
        if (resumed) publishInput(PublicationSource.SETTINGS, neutralControls = true) else pad.publishRenderState()
    }

    private fun interactiveWindow() =
        resumed && window.decorView.hasWindowFocus() && getSystemService(PowerManager::class.java).isInteractive

    private fun onInteractionChanged() {
        if (touchCancelPending && !interactiveWindow()) {
            inputHandler.removeCallbacks(resolveTouchCancel)
            touchCancelPending = false
        }
        updateInputAvailability()
    }

    private fun surfaceAvailabilityChanged(ready: Boolean) {
        if (ready) {
            updateInputAvailability()
            return
        }
        if (!inputAvailable) {
            pad.clearInteractiveInput()
            return
        }
        // Retire prepared packets first, then use the normal focus/stop path.
        link.withdrawForModal(this)
        updateInputAvailability()
        // A real owner publication, disabled and ineligible for activation.
        // No new touch or sensor sample is implied by losing the surface.
        engine.inputForSession(link.view, inputTimeUs(), 0, 0, false, ++nextPublicationId)
            ?.let { link.publish(it) }
        pad.publishRenderState()
    }

    private fun updateInputAvailability() {
        val available = pad.surfaceReady && interactiveWindow() && !touchCancelPending
        if (inputAvailable == available) return
        inputAvailable = available
        inputAvailableSinceNs = if (available) SystemClock.elapsedRealtimeNanos() else Long.MAX_VALUE
        link.setInteractive(this, available)
        if (!available) {
            truckStrip?.cancelTouches()
            pad.clearInteractiveInput()
            latency.clearTouch()
            if (link.view.connected) engine.setPaused(true)
            engine.gyroSteering = 0f
            engine.gyroReady = false
            gyro.clearMotion()
            lastGyroSample = null
        }
        inputBoundary(InputBoundary.INTERACTIVE, if (available) 1 else 0)
        syncInputPulse()
    }

    private fun onControlCancelled(cause: PauseCause) {
        if (!interactiveWindow()) {
            onInteractionChanged()
            return
        }
        if (cause == PauseCause.TOUCH_CANCELLED) {
            // Android can cancel the gesture just before delivering focus loss or onPause.
            // Suspend output immediately and require fresh controls afterward.
            if (!touchCancelPending) {
                touchCancelPending = true
                updateInputAvailability()
                inputHandler.postDelayed(resolveTouchCancel, 120)
            }
        } else {
            link.prepareControls(cause)
            if (!link.view.offlinePractice) engine.setPaused(true)
        }
    }

    private fun settingsGroupLayout() = LinearLayout.LayoutParams(-1, -2).apply {
        bottomMargin = dp(ControlCenterStyle.GROUP_GAP)
    }

    private fun settingsGroup(parent: LinearLayout, title: Int, experimental: Boolean = false) =
        ControlCenterGroup(this, getString(title), experimental).also { parent.addView(it, settingsGroupLayout()) }

    private fun settingsNote(title: Int) = ControlCenterStyle.note(this, getString(title))

    private fun settingsActionLayout() = LinearLayout.LayoutParams(-2, -2)

    private fun settingsOptions(vararg titles: String) = ControlCenterOptions(this, titles)

    private fun settingSlider(title: String, minimum: Int, maximum: Int, current: Int, unit: String,
                              default: Int, format: ((Int) -> String)? = null, update: (Int) -> Unit): ControlCenterSliderRow {
        fun display(value: Int) = format?.invoke(value) ?: "$value$unit"
        val readout = ControlCenterStyle.value(this, display(current)).apply {
            background = ControlCenterStyle.shape(this@MainActivity, ControlCenterStyle.inset,
                ControlCenterStyle.CONTROL_RADIUS, ControlCenterStyle.line)
            setPaddingRelative(dp(7), dp(3), dp(7), dp(3))
            minimumWidth = maxOf(dp(76), kotlin.math.ceil(maxOf(paint.measureText(display(minimum)),
                paint.measureText(display(maximum)))).toInt() + paddingStart + paddingEnd)
        }
        fun applyValue(value: Int) {
            readout.text = display(value)
            update(value)
        }
        val track = SeekBar(this).apply {
            contentDescription = title
            ControlCenterStyle.slider(this)
            max = maximum-minimum; progress = current-minimum
            setOnSeekBarChangeListener(object : SeekBar.OnSeekBarChangeListener {
                override fun onProgressChanged(seek: SeekBar?, progress: Int, fromUser: Boolean) {
                    applyValue(progress + minimum)
                }
                override fun onStartTrackingTouch(seek: SeekBar?) {}
                override fun onStopTrackingTouch(seek: SeekBar?) {}
            })
        }
        return ControlCenterSliderRow(this, ControlCenterStyle.label(this, title), readout, track) {
            val position = default - minimum
            // A saved fractional value can round to the default thumb position.
            if (track.progress == position) applyValue(default) else track.progress = position
        }
    }

    private fun pedalDirectionHint(direction: ThrottleDirection) =
        if (direction == ThrottleDirection.UP) R.string.control_center_pedal_up_help
        else R.string.control_center_pedal_down_help

    private fun addThrottleDirectionSetting(panel: LinearLayout, onChange: (ThrottleDirection) -> Unit) {
        val directions = listOf(ThrottleDirection.UP, ThrottleDirection.DOWN)
        val group = settingsOptions(getString(R.string.throttle_direction_up), getString(R.string.throttle_direction_down))
        group.check(group.getChildAt(directions.indexOf(engine.throttleDirection)).id)
        // Select the stored value before installing the listener.
        group.setOnCheckedChangeListener { choices, id ->
            val direction = directions.getOrNull(choices.indexOfChild(choices.findViewById(id)))
            if (direction != null && engine.throttleDirection != direction) {
                pad.setThrottleDirection(direction)
                throttleDirectionPreferences.save(direction)
                onChange(direction)
            }
        }
        panel.addView(group)
        panel.addView(settingsNote(R.string.throttle_direction_hint))
    }

    private fun addUdpRateSettings(panel: LinearLayout) {
        panel.addView(settingsNote(R.string.udp_rate_hint))
        val rates = UdpRate.entries
        val choices = settingsOptions(*rates.map { rate ->
            if (rate == UdpRate.DEFAULT) getString(R.string.udp_rate_default, rate.hz)
            else getString(R.string.udp_rate_option, rate.hz)
        }.toTypedArray())
        choices.check(choices.getChildAt(rates.indexOf(link.udpRate)).id)
        rates.forEachIndexed { index, rate ->
            choices.getChildAt(index).setOnClickListener {
                if (link.udpRate != rate) {
                    link.udpRate = rate
                    inputCadence.useRate(rate)
                    prefs.edit { putInt(UDP_RATE_PREFERENCE,rate.hz) }
                    if (resumed && engine.mode == DrivingMode.GYRO) updateSensorSubscription()
                    else describeSensor()
                    describeFallback()
                    syncInputPulse(reschedule = true)
                }
            }
        }
        panel.addView(choices)
    }

    /** All changes save immediately. Build haptic controls in small groups before attaching them. */
    private suspend fun SequenceScope<Unit>.addNeutralHapticSettings(panel: ControlCenterGroup): () -> Unit {
        var open=true
        val context = this@MainActivity
        val capabilities = settingsNote(R.string.haptic_checking)
        val intensityTitle = ControlCenterStyle.heading(context, getString(R.string.haptic_intensity))
        val intensityGroup = settingsOptions(getString(R.string.haptic_light), getString(R.string.haptic_medium),
            getString(R.string.haptic_strong))
        val choices = listOf(HapticIntensity.LIGHT, HapticIntensity.MEDIUM, HapticIntensity.STRONG).mapIndexed { index, value ->
            intensityGroup.getChildAt(index) to value
        }
        intensityGroup.check(choices.first { it.second==pad.neutralHapticSettings.intensity }.first.id)
        yield(Unit)
        val durationTitle = ControlCenterStyle.label(context, "")
        fun updateDurationTitle() {
            durationTitle.text=getString(R.string.haptic_duration,pad.neutralHapticSettings.durationMs)
        }
        updateDurationTitle()
        val duration=SeekBar(context).apply {
            ControlCenterStyle.slider(this)
            max=(NeutralHapticSettings.MAX_DURATION_MS-NeutralHapticSettings.MIN_DURATION_MS)/NeutralHapticSettings.STEP_MS
            progress=(pad.neutralHapticSettings.durationMs-NeutralHapticSettings.MIN_DURATION_MS)/NeutralHapticSettings.STEP_MS
            contentDescription=getString(R.string.haptic_duration_accessibility)
        }
        val testVibration = ControlCenterStyle.button(context, getString(R.string.test_pedal_vibration)) {
            pad.testNeutralVibration {}
        }
        yield(Unit)
        val vibration = Switch(context).apply {
            ControlCenterStyle.toggle(this)
            text = getString(R.string.pedal_vibration_description)
            isChecked = pad.neutralHapticSettings.enabled
        }
        fun updateAvailability() {
            val hardware = pad.neutralVibrationCapabilities
            val available = hardware.ready && hardware.available
            val enabled = available && pad.neutralHapticSettings.enabled
            capabilities.visibility = if (available) View.GONE else View.VISIBLE
            if (!available) capabilities.setText(if (hardware.ready) R.string.haptic_unavailable else R.string.haptic_checking)
            vibration.visibility = if (available) View.VISIBLE else View.GONE
            intensityTitle.visibility = if (available && hardware.amplitudeControl) View.VISIBLE else View.GONE
            intensityGroup.visibility = intensityTitle.visibility
            choices.forEach { it.first.isEnabled = enabled && hardware.amplitudeControl }
            durationTitle.visibility = vibration.visibility
            duration.visibility = vibration.visibility
            testVibration.visibility = vibration.visibility
            duration.isEnabled = enabled
            durationTitle.isEnabled = enabled
            testVibration.isEnabled = enabled
        }
        fun changed(value: NeutralHapticSettings) {
            if(!open || value==pad.neutralHapticSettings) return
            pad.neutralHapticSettings=value
            hapticPreferences.save(value)
            updateAvailability()
            updateDurationTitle()
            if (value.enabled) pad.previewNeutralVibration {}
        }
        vibration.setOnCheckedChangeListener { _, enabled ->
            changed(pad.neutralHapticSettings.copy(enabled = enabled))
        }
        panel.addView(vibration)
        panel.addView(capabilities)
        panel.addView(intensityTitle)
        panel.addView(intensityGroup)
        panel.addView(durationTitle)
        panel.addView(duration)
        panel.addView(testVibration, settingsActionLayout())
        intensityGroup.setOnCheckedChangeListener { _,id ->
            choices.firstOrNull { it.first.id==id }?.let { changed(pad.neutralHapticSettings.copy(intensity=it.second)) }
        }
        duration.setOnSeekBarChangeListener(object : SeekBar.OnSeekBarChangeListener {
            override fun onProgressChanged(seek: SeekBar?,progress: Int,fromUser: Boolean) {
                if(fromUser) changed(pad.neutralHapticSettings.copy(durationMs=NeutralHapticSettings.MIN_DURATION_MS+progress*NeutralHapticSettings.STEP_MS))
            }
            override fun onStartTrackingTouch(seek: SeekBar?) {}
            override fun onStopTrackingTouch(seek: SeekBar?) {}
        })
        panel.addReset {
            val defaults = NeutralHapticSettings()
            changed(defaults)
            vibration.isChecked = defaults.enabled
            intensityGroup.check(choices.first { it.second == defaults.intensity }.first.id)
            duration.progress = (defaults.durationMs - NeutralHapticSettings.MIN_DURATION_MS) / NeutralHapticSettings.STEP_MS
        }
        updateAvailability()
        pad.refreshNeutralVibration { if (open) updateAvailability() }
        return { open=false;pad.cancelNeutralHaptics() }
    }

    override fun onResume() {
        super.onResume(); resumed=true
        inputBoundary(InputBoundary.ACTIVITY, 1)
        link.attachUi(this, ::requestStatusRefresh)
        if (digitalCockpit) link.useDigital(this, true)
        getSystemService(DisplayManager::class.java).registerDisplayListener(gyroDisplayListener, inputHandler)
        updateGyroDisplay()
        onInteractionChanged()
        if (BuildConfig.HUD_RECORDER) AndroidFlight.hud.lifecycle(HudEvent.FOREGROUND, link.cockpitConnection())
        if (BuildConfig.FLIGHT_RECORDER)
            AndroidFlight.recorder.add(FlightKind.LIFECYCLE, AndroidFlight.now(), link.diagnosticSession,
                link.view.epoch, reason=FlightReason.FOREGROUND)
        engine.bindConnection(link.view)
        updateSensorSubscription()
        syncInputPulse()
        requestStatusRefresh()
        val pending = pendingVisibleConnection
        pendingVisibleConnection = null
        if (pending != null) beginConnection(pending)
        if (Build.VERSION.SDK_INT >= 30) {
            window.insetsController?.hide(WindowInsets.Type.systemBars())
            window.insetsController?.systemBarsBehavior=WindowInsetsController.BEHAVIOR_SHOW_TRANSIENT_BARS_BY_SWIPE
        } else {
            @Suppress("DEPRECATION")
            window.decorView.systemUiVisibility = window.decorView.systemUiVisibility or
                View.SYSTEM_UI_FLAG_FULLSCREEN or View.SYSTEM_UI_FLAG_HIDE_NAVIGATION or View.SYSTEM_UI_FLAG_IMMERSIVE_STICKY
        }
    }
    private fun describeFallback() {
        inputBoundary(InputBoundary.FALLBACK_RATE, inputCadence.intervalMs, GYRO_HELD_EVALUATION_MS)
    }

    private fun describeSensor() {
        val diagnostics = inputDiagnostics ?: return
        sensor?.let {
            val rate = link.udpRate
            val request = rate.gyroRequestUs(it.minDelay)
            diagnostics.capabilities(it.type, it.minDelay, it.maxDelay, it.fifoReservedEventCount,
                it.fifoMaxEventCount, it.reportingMode, request)
            inputBoundary(InputBoundary.SENSOR_RATE, rate.gyroTargetUs.toLong(), request.toLong())
        }
    }

    private fun updateSensorSubscription() {
        val previous = motionInput
        motionInput = null
        link.freshness.gyro = null
        previous?.let {
            it.retire()
            manager.unregisterListener(it)
            inputBoundary(InputBoundary.SENSOR, 0, it.diagnosticId)
            // The sensor can rebase world heading. A gravity center is invariant to that.
            // Discard filtering and all previous neutral evidence; the new registration must
            // supply a fresh sample and the normal Receiver proof before activation.
            if (gyro.calibrated) {
                if (resumed && link.view.connected) {
                    link.prepareControls(PauseCause.GYRO_SUBSCRIPTION_RESTART)
                    engine.setPaused(true)
                }
                gyro.clearMotion()
                engine.gyroReady = false
                engine.gyroSteering = 0f
            }
        }
        lastGyroSample = null
        if (resumed && engine.mode == DrivingMode.GYRO) {
            sensor?.let {
                val worker = sensorThread ?: HandlerThread("DriveBenchMotion").also {
                    it.start()
                    sensorThread = it
                }
                val listener = MotionInput()
                describeSensor()
                if (manager.registerListener(listener, it, link.udpRate.gyroRequestUs(it.minDelay), 0,
                        Handler(worker.looper))) {
                    motionInput = listener
                    inputBoundary(InputBoundary.SENSOR, 1, listener.diagnosticId)
                    link.freshness.gyro = listener.history
                } else {
                    listener.retire()
                    inputBoundary(InputBoundary.SENSOR, -1, listener.diagnosticId)
                }
            }
        }
        if (motionInput == null) {
            sensorThread?.quitSafely()
            sensorThread = null
        }
    }

    private inner class MotionInput : SensorEventListener {
        val diagnosticId = SystemClock.elapsedRealtimeNanos()
        private val samples = GyroSampleMailbox()
        val latest get() = samples.latest
        val invalidMeasurementNs get() = samples.invalidMeasurementNs
        fun clear() = samples.clear()
        fun retire() {
            samples.retire()
            inputHandler.removeCallbacks(deliver)
        }
        val history = FreshnessLane(8)
        private val queued = AtomicBoolean()
        @Volatile private var requestUs = 0L
        private var previousArtSensorUs = 0L
        private val deliver = Runnable {
            val entered = if (BuildConfig.MINIMAL_DIAGNOSTICS) 0L else inputTimeUs()
            val request = if (BuildConfig.MINIMAL_DIAGNOSTICS) 0L else requestUs
            // Clear before reading the mailbox, so a concurrent arrival can queue another pass.
            queued.set(false)
            val sample = latest
            val eligible = motionInput === this && inputAvailable && gyro.calibrated && sample != null && sample !== lastGyroSample
            if (!BuildConfig.MINIMAL_DIAGNOSTICS && motionInput === this) link.freshness.main.mark(FreshnessMark.GYRO_DELIVERY, entered,
                (sample?.timestamp ?: 0L) / 1000, if (eligible) 1 else 0, request)
            if (eligible) publishInput(PublicationSource.GYRO)
        }

        override fun onSensorChanged(event: SensorEvent) {
            if (samples.retired) return
            val callbackNs = SystemClock.elapsedRealtimeNanos()
            val callback = callbackNs / 1000
            val timestamp = event.timestamp / 1000
            if (BuildConfig.ART_ENGINEERING) ArtLabTrace.active?.add(ArtLabTrace.Stage.SENSOR_DELIVERY, callback, callback - timestamp)
            if (!BuildConfig.MINIMAL_DIAGNOSTICS) history.mark(FreshnessMark.GYRO_CALLBACK, callback, timestamp)
            samples.receive(event.values, event.timestamp, callbackNs) { sample ->
                if (BuildConfig.ART_ENGINEERING) {
                    ArtLabTrace.active?.elapsed(ArtLabTrace.Stage.SENSOR_CALLBACK, callback)
                    if (sample != null && ArtLabTrace.active != null) {
                        if (previousArtSensorUs != 0L)
                            ArtLabTrace.active?.add(ArtLabTrace.Stage.SENSOR_SAMPLE_GAP, timestamp, timestamp - previousArtSensorUs)
                        previousArtSensorUs = timestamp
                    }
                }
                if (!BuildConfig.MINIMAL_DIAGNOSTICS) latency.active?.event(AndroidLatencyTrace.Event.gyro, link.diagnosticSession, timestamp,
                    callback, flags = if (sample != null) 1 else 0)
                inputDiagnostics?.let { diagnostics ->
                    val state = link.view
                    diagnostics.sensor(callback, diagnosticId, event.timestamp, sample,
                        state.phase == DrivePhase.DRIVING && state.armed)
                }
            } ?: return
            if (BuildConfig.FLIGHT_RECORDER) {
                val at = AndroidFlight.now()
                AndroidFlight.recorder.add(FlightKind.INPUT_CAPTURE, at, link.diagnosticSession,
                    a=at-event.timestamp/1000, reason=FlightReason.GYRO)
            }
            if (!samples.retired && gyro.calibrated && queued.compareAndSet(false, true)) {
                if (!BuildConfig.MINIMAL_DIAGNOSTICS) requestUs = inputTimeUs()
                inputHandler.post(deliver)
                if (!BuildConfig.MINIMAL_DIAGNOSTICS) history.mark(FreshnessMark.GYRO_QUEUED, requestUs, event.timestamp / 1000)
            }
        }

        override fun onAccuracyChanged(sensor: Sensor?, accuracy: Int) {}
    }
    @Suppress("DEPRECATION")
    @Deprecated("Back callback fallback for older Android versions")
    override fun onBackPressed() {
        val panel = controlCenter
        if (connectionHub != null) connectionHub?.goBack() else if (panel != null) panel.goBack() else super.onBackPressed()
    }
    override fun onPause() {
        getSystemService(DisplayManager::class.java).unregisterDisplayListener(gyroDisplayListener)
        connectionHub?.dismiss()
        if (BuildConfig.HUD_RECORDER) AndroidFlight.hud.lifecycle(HudEvent.BACKGROUND, link.cockpitConnection())
        if (BuildConfig.FLIGHT_RECORDER)
            AndroidFlight.recorder.add(FlightKind.LIFECYCLE, AndroidFlight.now(), link.diagnosticSession,
                link.view.epoch, reason=FlightReason.BACKGROUND)
        resumed = false
        inputBoundary(InputBoundary.ACTIVITY, 0)
        latency.active?.warning(false, link.diagnosticSession, inputTimeUs())
        onInteractionChanged()
        link.detachUi(this)
        controlCenter?.dismiss()
        pad.cancelNeutralHaptics()
        engine.setPaused(true)
        syncInputPulse();readoutSchedule.stop()
        updateSensorSubscription()
        engine.releaseAll(); engine.gyroSteering=0f; engine.gyroReady=false
        if (BuildConfig.FLIGHT_RECORDER) AndroidFlight.persistOnPause()
        super.onPause()
    }
    override fun onWindowFocusChanged(hasFocus: Boolean) {
        super.onWindowFocusChanged(hasFocus)
        if (BuildConfig.FLIGHT_RECORDER && ::link.isInitialized) AndroidFlight.recorder.add(FlightKind.LIFECYCLE, AndroidFlight.now(),
            link.diagnosticSession, link.view.epoch, flags=if(hasFocus) 1 else 0, reason=FlightReason.FOCUS)
        if (::pad.isInitialized) {
            if (hasFocus) updateGyroDisplay()
            onInteractionChanged()
        }
    }
    override fun onDestroy() {
        shadeAnimation?.cancel()
        link.detachUi(this)
        inputHandler.removeCallbacks(resolveTouchCancel)
        inputHandler.removeCallbacks(statusRefresh)
        unregisterReceiver(screenReceiver)
        super.onDestroy()
    }
    private fun dp(value: Int)=(value*resources.displayMetrics.density).toInt()
    private fun label(value: String, size: Float, color: Int)=TextView(this).apply { text=value; textSize=size; setTextColor(color); gravity=Gravity.CENTER_VERTICAL }
    private fun button(value: String, click: () -> Unit)=Button(this).apply {
        text=value; textSize=13f; isAllCaps=false; minWidth=0; minimumWidth=0; setPadding(dp(8),0,dp(8),0)
        setOnClickListener { click() }
    }
}
