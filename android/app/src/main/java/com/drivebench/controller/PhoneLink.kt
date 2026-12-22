package com.drivebench.controller

import android.content.Context
import android.net.ConnectivityManager
import android.net.Network
import android.net.NetworkCapabilities
import android.os.Build
import android.os.SystemClock
import org.json.JSONObject
import java.io.DataInputStream
import java.io.DataOutputStream
import java.io.IOException
import java.net.*
import java.security.SecureRandom
import java.security.cert.X509Certificate
import java.util.Base64
import java.util.concurrent.Executors
import javax.net.ssl.*

/** Lifecycle-scoped sockets. The worker never renews a stale UI/sensor snapshot. */
class PhoneLink(context: Context, private val latency: AndroidLatencyTrace = AndroidLatencyTrace()) {
    internal val freshness = InputFreshnessDiagnostics()
    private val flight = if (BuildConfig.FLIGHT_RECORDER) AndroidFlight.recorder else null
    internal val diagnosticSession get() = current?.id ?: 0L
    private fun failureReason(error: Exception) = when (error) {
        is SocketTimeoutException -> FlightReason.TIMEOUT
        is SSLException -> FlightReason.AUTHENTICATION
        is IOException -> FlightReason.SOCKET
        else -> FlightReason.REJECTED
    }
    private val connectivity = context.applicationContext.getSystemService(Context.CONNECTIVITY_SERVICE) as ConnectivityManager
    @Volatile private var connectionView = LinkView()
    val view get() = current?.state?.view ?: connectionView
    @Volatile var snapshot = PhoneSnapshot()
    @Volatile internal var udpRate = UdpRate.DEFAULT
    private class Ui(val owner: Any, val refresh: () -> Unit) {
        @Volatile var digital = false
    }
    @Volatile private var ui: Ui? = null
    private var interactive = false

    internal fun attachUi(owner: Any, refresh: () -> Unit) = synchronized(connectionGate) {
        ui?.takeIf { it.owner !== owner }?.let { setInteractive(it.owner, false) }
        current?.state?.useDigital(false, now())
        ui = Ui(owner, refresh)
    }

    internal fun setInteractive(owner: Any, available: Boolean) = synchronized(connectionGate) {
        if (ui?.owner !== owner || interactive == available) return@synchronized
        interactive = available
        if (available) snapshot = PhoneSnapshot()
        current?.state?.setInteractive(available, now())
        if (!available) snapshot = PhoneSnapshot()
    }

    internal fun detachUi(owner: Any) = synchronized(connectionGate) {
        if (ui?.owner !== owner) return@synchronized
        setInteractive(owner, false)
        ui = null
    }

    // One process-local failure survives teardown and a subsequent successful connection.
    private var lastPairingFailure: PairingFailure? = null
    internal fun connectionExport() = synchronized(connectionGate) {
        ConnectionExport(lastPairingFailure, wifi.report(), transportReport)
    }
    internal fun parseInvitation(text: String): PairInfo = try {
        PairInfo.parse(text)
    } catch (error: Exception) {
        synchronized(connectionGate) {
            if (!connectionActive)
                lastPairingFailure = PairingFailure.capture(now(),
                    if (error is EndpointValidationException) ConnectionStep.ENDPOINT_VALIDATION else ConnectionStep.INVITATION,
                    PairingOutcome.FAILED, error)
        }
        throw error
    }

    internal fun connectionServiceFailed(error: RuntimeException) = synchronized(connectionGate) {
        lastPairingFailure = PairingFailure.capture(now(), ConnectionStep.CONNECTION_SERVICE, PairingOutcome.FAILED, error)
        connectionView = LinkView(stage = LinkStage.FAILED,
            reason = trace.fail(ConnectionStep.CONNECTION_SERVICE, error))
    }
    @Volatile private var current: Session? = null
    private val vault = PairingVault(context.applicationContext)
    private var savedPairingUnreadable = false
    @Volatile private var remembered: List<TrustedPc> = try { vault.load() }
        catch (_: Exception) {
            savedPairingUnreadable = true
            connectionView = LinkView(reason = "Saved pairing could not be opened · scan a fresh QR", stage = LinkStage.FAILED)
            emptyList()
        }
    val canReconnect get() = remembered.isNotEmpty()
    val rememberedAddress get() = remembered.firstOrNull()?.wifiEndpoint?.host.orEmpty()
    val wantsDriving get() = view.phase==DrivePhase.ARM_PENDING || view.phase==DrivePhase.DRIVING || view.phase==DrivePhase.RECOVERING
    private val connectionGate = Any()
    private val wifiChanged = Object()
    @Volatile private var trace = ConnectionTrace()
    private val pauses=PauseHistory()
    private val wifi = WifiLatency(context)
    @Volatile internal var transport = ConnectionTransport.WIFI
        private set
    @Volatile private var transportReport = "Transport: no connection attempted"
    private val attempt = ConnectionAttempt({ if (transport == ConnectionTransport.WIFI) wifi.beginPairing() }) { reason ->
        wifi.endConnection(reason)
        closeWifiMonitoring()
    }
    internal val connectionActive get() = attempt.isActive
    private var wifiMonitoring: WifiConnectionMonitoring? = null
    @Volatile private var lastTiming=""
    @Volatile private var pcVersion="not reported by this receiver"
    fun connectionReport(contactResets: List<ContactReset> = snapshot.contactResets): String {
        val history=pauses.report()
        val contacts="Touch resets (last 8 actual contact clears): "+contactResets.joinToString { "#${it.sequence} ${it.reason} (${it.contacts} contacts)" }
        val timing = if (BuildConfig.MINIMAL_DIAGNOSTICS) "Minimal timing is exported from Control Center after stopping a capture."
            else "Timing scope: current traffic session; pause history can include earlier sessions\n" + (current?.timing?.report(now()) ?: lastTiming)
        val session=current?.state
        val sessionDiagnostics=session?.let {
            "PC fresh-input recoveries (current session): ${it.acceptedRecoveries}\n${it.neutralProofReport()}\n" +
                "Control preparation: ${cockpitConnection().activationBlock()}\n"
        }.orEmpty()
        return (trace.report(BuildConfig.VERSION_NAME + " · " + BuildConfig.CANDIDATE_LABEL)+"\nPC receiver version: $pcVersion\nSource hold: ${SessionCoordinator.SOURCE_HOLD_US/1000} ms\nUDP transmission target: ${udpRate.hz} Hz\n"+sessionDiagnostics+contacts+"\n"+history+"\n"+timing).take(12_000) +
            "\n\n" + transportReport + "\n" + wifi.report() + "\n\n" + freshness.report()
    }
    private class Session(val request: PairingRequest, val network: Network?, val usb: UsbInterface?, val trace: ConnectionTrace, pauses: PauseHistory,
        availabilityChanged: (() -> Unit)?) {
        @Volatile var step=ConnectionStep.TLS_CONTEXT
        @Volatile var alive = true
        @Volatile var raw: Socket? = null
        @Volatile var tls: SSLSocket? = null
        @Volatile var udp: DatagramSocket? = null
        val usbLookup = usb?.let { UsbInterface.Lookup(request.endpoint.host) }
        val senderHistory = FreshnessLane(8)
        val timing=LinkTiming()
        val wake = if (BuildConfig.CHANGE_AWARE) ChangeWake() else null
        val state=SessionCoordinator(pauses,timing) { SystemClock.elapsedRealtimeNanos() / 1000 }.apply {
            changeWake = this@Session.wake
            freshnessClock = { SystemClock.elapsedRealtimeNanos() / 1000 }
            activationAvailabilityChanged = availabilityChanged
            if (BuildConfig.FLIGHT_RECORDER) flight=AndroidFlight.recorder
            if (BuildConfig.HUD_RECORDER) hud=AndroidFlight.hud
            stage(LinkStage.CONNECTING, if (usb == null) "Preparing Wi-Fi…" else "Preparing USB…")
        }
        @Volatile var disconnectRequested = false
        @Volatile var buttonProtocol = false
        var maxRateHint = 0
        @Volatile var digitalProtocol = false
        var id = 0L
        val sender = Executors.newSingleThreadExecutor()
        fun close() { alive=false; state.close(SystemClock.elapsedRealtimeNanos() / 1000); sender.shutdownNow(); try { udp?.close() } catch (_: Exception) {}; try { raw?.close() } catch (_: Exception) {} }
    }
    private fun startWifiMonitoring(attemptTrace: ConnectionTrace) {
        val monitoring = WifiConnectionMonitoring(connectivity, attemptTrace, {
            synchronized(wifiChanged) { wifiChanged.notifyAll() }
        }) { owner, network ->
            synchronized(connectionGate) {
                if (wifiMonitoring !== owner) return@synchronized
                current?.takeIf { it.usb == null && it.network == network }?.let {
                    it.trace.event("Selected Wi-Fi Network removed · closing bound session")
                    flight?.add(FlightKind.WIFI, now(), it.id, it.state.view.epoch,
                        reason=FlightReason.END, incident=true)
                    end(it, "Wi-Fi changed · Reconnect", outcome = PairingOutcome.NETWORK_LOST)
                }
            }
        }
        wifiMonitoring = monitoring
        monitoring.start()
    }

    private fun closeWifiMonitoring() {
        val monitoring = wifiMonitoring
        wifiMonitoring = null
        monitoring?.close()
    }

    internal fun cockpitConnection(): CockpitConnection {
        val at=now()
        val s=current ?: return CockpitConnection(connectionView,false,sampledAtUs=at)
        val connection=s.state.cockpitConnection(at,s.disconnectRequested,s.id)
        return if(s.alive && current===s)
            connection.copy(inputBlock = snapshot.activationInputBlock(connection.sampledAtUs, connection.view.epoch))
        else CockpitConnection(connectionView,false,sampledAtUs=at)
    }
    fun publish(value: PhoneSnapshot) = publish(value, false)

    internal fun publish(value: PhoneSnapshot, record: Boolean, inputOwner: Any? = null) {
        if (inputOwner != null && ui?.digital == true) synchronized(connectionGate) {
            val session = current
            if (ui?.owner === inputOwner && session?.digitalProtocol == true)
                session.state.publishDigital(value)
        }
        if (record) value.diagnosticPublicationUs = now()
        val run = latency.active
        val wake = if (BuildConfig.CHANGE_AWARE) current?.wake else null
        val changed = wake != null && udpRate == UdpRate.EXPERIMENT_500 && LanWire.changed(snapshot, value)
        val beforePublish = if (run?.precision != null) now() else 0L
        snapshot = if (BuildConfig.MINIMAL_DIAGNOSTICS || run == null || !run.hasRoom || !value.enabled) value
            else value.copy(latencyStamp = latency.publish(run, now()))
        val afterPublish = if (run?.precision != null) now() else 0L
        if (changed) wake?.signal(movement = value.enabled)
        run?.precision?.publication(value, beforePublish, afterPublish)
        flight?.add(FlightKind.INPUT_PUBLISHED, now(), diagnosticSession, value.recoveryEpoch,
            a=value.producedUs, b=value.steeringUs, c=value.sensorUs, d=value.armGeneration,
            flags=(if(value.enabled) 1 else 0) or (value.disabledReason.ordinal shl 1))
    }
    internal fun connectInvitation(invitation: PairInfo) = synchronized(connectionGate) {
        if (connectionActive) return@synchronized
        connect(PairingRequest.invitation(invitation, invitation.transport, savedPc(invitation.pin)))
    }

    private fun connect(request: PairingRequest, binding: ReconnectBinding? = null) {
        val selectedTransport = request.transport
        disconnect("Finding the ${selectedTransport.label} connection to your PC…", LinkStage.FINDING_WIFI)
        transport = selectedTransport
        transportReport = "Transport requested: ${selectedTransport.label}; awaiting interface"
        if (selectedTransport == ConnectionTransport.USB)
            transportReport += "; Android API=${Build.VERSION.SDK_INT}; kernel=" +
                (System.getProperty("os.version") ?: "unknown").take(100).filter { it.isLetterOrDigit() || it in ".-+_" }
        val selectionStep = if (selectedTransport == ConnectionTransport.USB) ConnectionStep.USB_SELECTION else ConnectionStep.WIFI_SELECTION
        val attemptTrace = ConnectionTrace()
        trace = attemptTrace
        pauses.resume()
        attemptTrace.event("PC ${request.endpoint}; ${if (request.resume) "reconnect" else "new pairing"}")
        try {
            if (selectedTransport == ConnectionTransport.WIFI) startWifiMonitoring(attemptTrace)
            attempt.start { token ->
                Thread({ connectOnWorker(request, binding, attemptTrace, token, selectionStep) }, "DriveBenchControl").start()
            }
        } catch (error: RuntimeException) {
            closeWifiMonitoring()
            recordSelectionFailure(attemptTrace, selectionStep, error)
        }
    }

    private fun recordSelectionFailure(attemptTrace: ConnectionTrace, step: ConnectionStep, error: Exception) {
        lastPairingFailure = PairingFailure.capture(now(), step, PairingOutcome.FAILED, error)
        attemptTrace.fail(step, error)
        connectionView = LinkView(reason = attemptTrace.guidance(step), stage = LinkStage.FAILED)
    }

    private fun connectOnWorker(request: PairingRequest, binding: ReconnectBinding?, attemptTrace: ConnectionTrace, token: ConnectionAttempt.Token,
                                selectionStep: ConnectionStep) {
        val transport = request.transport
        val useUsb = transport == ConnectionTransport.USB
        try {
            val activeCapabilities=runCatching { connectivity.activeNetwork?.let { connectivity.getNetworkCapabilities(it) } }.getOrNull()
            attemptTrace.event("Default route: Wi-Fi=${activeCapabilities?.hasTransport(NetworkCapabilities.TRANSPORT_WIFI)==true}, cellular=${activeCapabilities?.hasTransport(NetworkCapabilities.TRANSPORT_CELLULAR)==true}, VPN=${activeCapabilities?.hasTransport(NetworkCapabilities.TRANSPORT_VPN)==true}")
            val until=now()+5_000_000
            var network: Network?=null
            var usb: UsbInterface? = null
            while(attempt.isCurrent(token) && now()<until) {
                if (useUsb) {
                    val expected = (binding as? ReconnectBinding.Usb)?.scope
                    usb = UsbInterface.find(request.endpoint.host, discover = request.resume && expected == null, expected = expected)
                    if (expected != null && usb != expected)
                        throw IOException("The discovered USB adapter changed. Refresh your computers and try again.")
                    network = usb?.takeUnless { it.linkLocal }?.let(connectivity::usbNetwork)
                } else {
                    val expected = (binding as? ReconnectBinding.Wifi)?.network
                    network = selectWifi(request.endpoint.host, expected)
                    if (expected != null && network == null)
                        throw IOException("The discovered Wi-Fi network changed. Refresh your computers and try again.")
                }
                if (network != null || usb != null) break
                synchronized(wifiChanged) { wifiChanged.wait(200) }
            }
            var currentRequest = request
            val trusted = request.saved
            val tether = usb
            if (binding == null && tether != null && trusted != null && attempt.isCurrent(token)) {
                val found = try { UsbEndpointDiscovery.find(trusted, tether, network) { attempt.isCurrent(token) } }
                    catch (_: IOException) { null }
                if (found != null) {
                    currentRequest = PairingRequest.reconnect(trusted, found, transport)
                    attemptTrace.event("Authenticated USB reconnect endpoint: $found")
                } else if (UsbInterface.choose(listOf(tether), request.endpoint.host) == null) {
                    throw IOException("No authenticated Receiver endpoint on the selected USB interface")
                }
            }
            val session = synchronized(connectionGate) {
                if(!attempt.isCurrent(token)) return
                val selected = network
                if (selected == null && usb == null) {
                    val outcome = if (useUsb) PairingOutcome.USB_UNAVAILABLE else PairingOutcome.WIFI_UNAVAILABLE
                    lastPairingFailure = PairingFailure.capture(now(), selectionStep, outcome)
                    connectionView = LinkView(reason = attemptTrace.guidance(selectionStep), stage = LinkStage.FAILED)
                    attempt.end("${if (request.resume) "reconnect" else "pairing"} timed out waiting for ${transport.label}", token)
                    return
                }
                val addresses=runCatching { connectivity.getLinkProperties(selected)?.linkAddresses.orEmpty().filter { it.address is Inet4Address }.joinToString { "${it.address.hostAddress}/${it.prefixLength}" } }.getOrDefault("unavailable")
                if (usb == null) {
                    transportReport = "Transport: Wi-Fi"
                    attemptTrace.event("Selected Wi-Fi; local IPv4=$addresses")
                    wifiMonitoring?.retain(checkNotNull(selected))
                } else {
                    val mechanism = if (usb.linkLocal) "IPv6 link-local scope"
                        else if (selected != null) "Android USB Network" else "SO_BINDTOIFINDEX"
                    transportReport = "Transport: USB; interface=${usb.name}; index=${usb.index}; binding=$mechanism"
                    attemptTrace.event("Selected USB; TCP destination ${currentRequest.endpoint}")
                }
                snapshot = PhoneSnapshot()
                Session(currentRequest, selected, usb, attemptTrace, pauses) { ui?.refresh?.invoke() }.also {
                    it.state.setInteractive(interactive, now())
                    current = it
                }
            }
            if (attempt.isCurrent(token)) run(session)
        } catch (error: Exception) {
            synchronized(connectionGate) {
                if (attempt.isCurrent(token)) {
                    recordSelectionFailure(attemptTrace, selectionStep, error)
                    attempt.end("${if (request.resume) "reconnect" else "pairing"} failed at $selectionStep", token)
                }
            }
        }
    }
    @Suppress("DEPRECATION") // One snapshot per selection attempt, with callback-driven change notifications.
    private fun selectWifi(pc: String, expected: Network? = null): Network? {
        val active=connectivity.activeNetwork
        val candidates=connectivity.allNetworks.mapNotNull { network ->
            if (expected != null && network != expected) return@mapNotNull null
            val capabilities=connectivity.getNetworkCapabilities(network) ?: return@mapNotNull null
            val prefixes=connectivity.getLinkProperties(network)?.linkAddresses.orEmpty().mapNotNull {
                if(it.address is Inet4Address) Ipv4Prefix(it.address.hostAddress ?: return@mapNotNull null,it.prefixLength) else null
            }
            WifiCandidate(network,capabilities.hasTransport(NetworkCapabilities.TRANSPORT_WIFI),
                capabilities.hasTransport(NetworkCapabilities.TRANSPORT_VPN),network==active,prefixes)
        }
        return WifiSelection.choose(candidates,pc)
    }
    fun reconnectAt(address: String) = synchronized(connectionGate) {
        if (connectionActive) return@synchronized
        val saved = remembered.firstOrNull() ?: return@synchronized
        try {
            connect(PairingRequest.reconnect(saved, SavedPairing.wifiAddress(saved, address), ConnectionTransport.WIFI))
        } catch (error: EndpointValidationException) {
            reportEndpointFailure(error)
        }
    }
    internal fun savedPc(pin: String) = remembered.firstOrNull { it.pin.equals(pin, true) }
    internal val connectedPcPin get() = current?.request?.pin
    internal val trustedPins get() = remembered.map { it.pin.lowercase() }.toSet()
    internal val savedComputers get() = remembered
    internal val savedWifiEndpoints get() = remembered.mapNotNull {
        val endpoint = it.wifiEndpoint ?: return@mapNotNull null
        DiscoveredPc(it.pin.lowercase(), "Saved PC", endpoint.host, endpoint.port, true)
    }

    internal fun reconnectSaved(pin: String, selected: ConnectionTransport, route: ReconnectRoute? = null) =
        synchronized(connectionGate) {
            if (connectionActive) return@synchronized
            val saved = savedPc(pin) ?: return@synchronized
            require(route == null || route.pin == saved.pin.lowercase() && route.transport == selected)
            val endpoint = route?.endpoint ?: saved.endpoint(selected) ?: return@synchronized
            try {
                connect(PairingRequest.reconnect(saved, endpoint, selected), route?.binding)
            } catch (error: EndpointValidationException) {
                reportEndpointFailure(error)
            }
        }

    internal fun reconnectWifi(pc: DiscoveredPc) = synchronized(connectionGate) {
        if (connectionActive || !pc.compatible) return@synchronized
        val route = pc.wifiRoute()
        if (route != null) reconnectSaved(pc.identity, ConnectionTransport.WIFI, route)
        else if (savedPc(pc.identity)?.wifiEndpoint == PcEndpoint(pc.host, pc.port))
            reconnectSaved(pc.identity, ConnectionTransport.WIFI)
    }

    private fun reportEndpointFailure(error: EndpointValidationException) {
        val endpointTrace = ConnectionTrace().also { trace = it }
        recordSelectionFailure(endpointTrace, ConnectionStep.ENDPOINT_VALIDATION, error)
    }
    internal fun changeSavedAddress(pin: String, address: String) {
        synchronized(connectionGate) {
            check(view.offlinePractice && current == null) { "Disconnect before editing a saved PC" }
            val old = savedPc(pin) ?: throw IllegalArgumentException("PC is no longer saved")
            val changed = SavedPairing.address(old, address)
            val records = remembered.map { if (it === old) changed else it }
            vault.save(records); remembered = records
        }
    }
    fun forgetPc(pin: String? = remembered.firstOrNull()?.pin) {
        synchronized(connectionGate) {
            check(view.offlinePractice && current == null) { "Disconnect before forgetting a PC" }
            val rest = SavedPairing.without(remembered, pin ?: return)
            if (rest.isEmpty()) vault.forget() else vault.save(rest)
            remembered = rest
        }
    }
    // Opt-in by the attached cockpit only. A legacy peer always stays on its negotiated format.
    internal fun useDigital(owner: Any, enabled: Boolean) = synchronized(connectionGate) {
        val attached = ui ?: return@synchronized
        if (attached.owner !== owner) return@synchronized
        attached.digital = enabled
        current?.let { it.state.useDigital(enabled && it.digitalProtocol, now()) }
    }

    internal fun withdrawForModal(owner: Any) = synchronized(connectionGate) {
        if (ui?.owner === owner) current?.state?.withdrawForModal(now())
    }

    internal fun changeTruckPage(owner: Any) = synchronized(connectionGate) {
        if (ui?.owner === owner) current?.state?.changeTruckPage(now())
    }

    internal fun digitalTarget(owner: Any, key: XboxKey, gesture: DigitalGesture) =
        DigitalTouchTarget(key, gesture) { digitalOwner(owner) }

    internal fun digitalOwner(owner: Any): SessionCoordinator? = synchronized(connectionGate) {
        val session = current
        if (ui?.owner === owner && ui?.digital == true && interactive && session != null &&
            session.digitalProtocol && session.alive && !session.disconnectRequested) session.state
        else null
    }

    internal fun canSendGameButton(): Boolean = current?.let {
        it.alive && it.buttonProtocol && !it.disconnectRequested && it.state.canTapGameButton()
    } == true
    internal val supportsDigitalButtons get() = current?.digitalProtocol == true
    internal val supportsGameButton get() = current?.buttonProtocol == true

    internal fun tapGameButton(owner: Any): Boolean = synchronized(connectionGate) {
        val session = current ?: return@synchronized false
        ui?.owner === owner && interactive && session.alive && session.buttonProtocol &&
            !session.disconnectRequested && session.state.tapGameButton(now())
    }

    internal fun dismissTask() = synchronized(connectionGate) {
        disconnect()
        snapshot = PhoneSnapshot()
        interactive = false
        ui = null
    }

    internal fun suspendGyroPosture() = synchronized(connectionGate) {
        current?.state?.suspendGyroPosture(now())
        snapshot = PhoneSnapshot()
    }

    internal fun prepareControls(cause: PauseCause) = synchronized(connectionGate) {
        current?.state?.release(cause, now())
        snapshot = PhoneSnapshot()
    }
    internal fun suspendStaleTouch() {
        val s = current ?: return
        val decision = s.state.suspendStaleTouch(now(), snapshot) ?: return
        latency.active?.compact?.input?.incident(s.id, decision)
        if (!BuildConfig.MINIMAL_DIAGNOSTICS) freshness.preserve(s.id, decision, null, s.senderHistory)
    }
    fun disconnectAfterRelease() {
        val session = current
        val state = session?.state?.view
        if (session == null || state == null || !state.connected || state.releaseConfirmed) {
            disconnect()
            return
        }
        session.disconnectRequested = true
        session.state.requestDisconnect(now())
    }
    fun disconnect(reason: String = "Disconnected · Tap Reconnect", stage: LinkStage = LinkStage.DISCONNECTED) {
        synchronized(connectionGate) {
            if (BuildConfig.FLIGHT_RECORDER) current?.let { flight?.add(FlightKind.SESSION, now(), it.id, it.state.view.epoch,
                reason=FlightReason.CANCELLED) }
            val requestEnd = if (current?.state?.view?.connected == true) "disconnected" else "pairing cancelled"
            current?.let {
                it.trace.event("Session ended · $requestEnd")
                it.close()
                lastTiming = it.timing.report(now())
            }
            connectionView = LinkView(reason = reason, stage = stage)
            current = null
            if (connectionActive && transport == ConnectionTransport.USB) transportReport += "; $requestEnd"
            attempt.end(requestEnd)
        }
        synchronized(wifiChanged) { wifiChanged.notifyAll() }
    }
    internal fun serviceStopped() = synchronized(connectionGate) {
        if (connectionActive) disconnect()
        closeWifiMonitoring()
        wifi.retryCleanup()
    }
    private fun end(s: Session, reason: String, stage: LinkStage = LinkStage.FAILED, timedOut: Boolean = false,
                    error: Exception? = null, outcome: PairingOutcome = PairingOutcome.FAILED) {
        if (stage == LinkStage.FAILED) synchronized(connectionGate) {
            if (current === s && s.alive && !s.state.view.connected)
                lastPairingFailure = PairingFailure.capture(now(), s.step, outcome, error)
        }
        flight?.add(FlightKind.SESSION, now(), s.id, s.state.view.epoch, a=s.step.ordinal.toLong(),
            reason=FlightReason.END, incident=stage==LinkStage.FAILED)
        val scope = if (s.state.view.connected) "connection" else if (s.request.resume) "reconnect" else "pairing"
        val requestEnd = when {
            timedOut -> "$scope timed out at ${s.step}"
            stage == LinkStage.FAILED -> "$scope failed at ${s.step}"
            else -> "disconnected"
        }
        finishSession(s, reason, stage, requestEnd)
    }
    private fun finishSession(s: Session, reason: String, stage: LinkStage, requestEnd: String) {
        s.close()
        synchronized(connectionGate) {
            if (current === s) {
                s.trace.event("Session ended · $requestEnd")
                lastTiming = s.timing.report(now())
                connectionView = LinkView(reason = reason, stage = stage)
                current = null
                if (s.usb != null) transportReport += if (s.step == ConnectionStep.USB_LOST)
                    "; USB interface lost; sockets closed" else "; session ended ($requestEnd)"
                attempt.end(requestEnd)
            }
        }
    }
    private fun stage(s: Session, value: LinkStage, reason: String) {
        synchronized(connectionGate) { if(current===s && s.alive) s.state.stage(value,reason) }
    }
    private fun step(s: Session,value: ConnectionStep) {
        s.step=value
        if(current===s && s.alive) {
            s.trace.event(value.name)
            flight?.add(FlightKind.CONTROL, now(), s.id, s.state.view.epoch, a=value.ordinal.toLong())
        }
    }
    private fun now()=SystemClock.elapsedRealtimeNanos()/1000
    private fun run(s: Session) {
        try {
            step(s,ConnectionStep.TLS_CONTEXT)
            val trust=object : X509TrustManager {
                override fun getAcceptedIssuers(): Array<X509Certificate> = emptyArray()
                override fun checkClientTrusted(chain: Array<out X509Certificate>?, authType: String?) { throw java.security.cert.CertificateException("Client certificates are not used") }
                override fun checkServerTrusted(chain: Array<out X509Certificate>?, authType: String?) {
                    val leaf=chain?.firstOrNull() ?: throw java.security.cert.CertificateException("Missing receiver certificate")
                    ReceiverIdentity.verify(leaf, s.request.pin)
                }
            }
            val ssl=SSLContext.getInstance("TLS").apply { init(null,arrayOf(trust),SecureRandom()) }
            val raw=Socket(); s.raw=raw; if (!s.alive) throw IOException("Cancelled")
            step(s, if (s.usb == null) ConnectionStep.WIFI_BIND else ConnectionStep.USB_TCP_BIND)
            if (s.usb == null) checkNotNull(s.network).bindSocket(raw) else s.usb.bind(raw, s.network)
            if (s.usb != null) {
                step(s, ConnectionStep.USB_UDP_BIND)
                val udp = DatagramSocket(null)
                s.udp = udp
                if (!s.alive) throw IOException("Cancelled")
                s.usb.bind(udp, s.network)
            }
            raw.tcpNoDelay=true; raw.soTimeout=30_000
            stage(s,LinkStage.CONNECTING,"Connecting to PC ${s.request.endpoint.host}…")
            step(s,ConnectionStep.TCP_CONNECT)
            raw.connect(s.usb?.endpoint(s.request.endpoint.host, s.request.endpoint.port) ?: InetSocketAddress(s.request.endpoint.host, s.request.endpoint.port), 5000)
            if (s.usb?.linkLocal == true) {
                step(s, ConnectionStep.USB_ROUTING)
                s.usb.verifyScope(raw.remoteSocketAddress)
            }
            stage(s,LinkStage.SECURING,"Verifying the PC connection…")
            step(s,ConnectionStep.TLS_WRAP)
            val tls=ssl.socketFactory.createSocket(raw,s.request.endpoint.host,s.request.endpoint.port,true) as SSLSocket; s.tls=tls
            tls.enabledProtocols=tls.supportedProtocols.filter { it=="TLSv1.2" || it=="TLSv1.3" }.toTypedArray()
            step(s,ConnectionStep.TLS_HANDSHAKE)
            tls.startHandshake()
            val frames = ControlFrames(DataInputStream(tls.inputStream), DataOutputStream(tls.outputStream))
            step(s,ConnectionStep.PAIR_SEND)
            val hello = JSONObject().put("v", 1).put("recovery", 4).put("automaticControls", 1).put("gameButton", 2).put("digitalButtons", 1).put("posture", 1)
                .put("token", s.request.invitationToken).put("resume", s.request.resume).put("name", Build.MODEL)
                .put("auth", 2).put("device", s.request.saved?.device.orEmpty())
            if (s.request.transport == ConnectionTransport.USB) hello.put("link", "usb")
            if (!s.request.resume) {
                val (device, credential) = vault.enrollment(s.request.pin)
                hello.put("enrollDevice", device).put("enrollCredential", credential)
            }
            frames.write(hello)
            stage(s, LinkStage.APPROVAL, if (s.request.resume) "Reconnecting to your PC…" else "Completing pairing with your PC…")
            step(s, if (s.request.resume) ConnectionStep.RECONNECT_AUTH else ConnectionStep.PC_APPROVAL)
            var welcome=frames.read()
            if (welcome.optString("type") == "error" && welcome.optString("code") == "transport") {
                end(s, "Choose the same connection type in DriveBench and Receiver.", outcome = PairingOutcome.INCOMPATIBLE)
                return
            }
            if (welcome.optString("type") == "error" && welcome.optString("code") == "incompatible") {
                end(s, "Update Android and the Windows Receiver from the same DriveBench release", outcome = PairingOutcome.INCOMPATIBLE)
                return
            }
            if (!s.request.transport.acceptsPeer(welcome.optString("link"))) {
                end(s, "Start the matching Receiver in ${s.request.transport.label} mode, then reconnect.", outcome = PairingOutcome.INCOMPATIBLE)
                return
            }
            if (s.request.resume) {
                val proof = s.request.reconnectProof(welcome.getString("type"), welcome.getInt("auth"), welcome.getString("nonce"))
                frames.write(JSONObject().put("type", "proof").put("proof", proof))
                welcome = frames.read()
                if (welcome.optString("type") != "welcome") throw IOException("Receiver rejected saved pairing")
            }
            step(s,ConnectionStep.SESSION_SETUP)
            s.buttonProtocol = welcome.optInt("gameButton", 0) == 2
            if (s.buttonProtocol && welcome.optInt("movementRateHints", 0) == 1) {
                s.maxRateHint = when (welcome.optInt("movementRateMax", 0)) {
                    500 -> 500
                    240 -> 240
                    else -> 0
                }
            }
            s.digitalProtocol = s.buttonProtocol && welcome.optInt("digitalButtons", 0) == 1 &&
                welcome.optInt("digitalInputBytes", 0) == LanWire.DIGITAL_INPUT_SIZE
            val expectedInputBytes = if (s.buttonProtocol) LanWire.BUTTON_INPUT_SIZE else LanWire.INPUT_SIZE
            if (welcome.optString("type") != "welcome" || welcome.optInt("v") != 1 ||
                !s.request.transport.acceptsPeer(welcome.optString("link")) ||
                welcome.optInt("automaticControls") != 1 || welcome.optInt("inputBytes") != expectedInputBytes ||
                welcome.optInt("statusBytes") != 80 || welcome.optInt("inputHz") != 60 || welcome.optInt("recovery") != 4 ||
                welcome.optLong("sourceHoldUs") != SessionCoordinator.SOURCE_HOLD_US ||
                welcome.optLong("recoveryWindowUs") != SessionCoordinator.RECOVERY_WINDOW_US ||
                welcome.optString("recoveryPolicy") != SessionCoordinator.RECOVERY_POLICY) {
                end(s, "Update Android and the Windows Receiver from the same DriveBench release", outcome = PairingOutcome.INCOMPATIBLE)
                return
            }
            s.trace.event(if (s.buttonProtocol) "Xbox Start/Menu negotiated (input v4)" else "Xbox Start/Menu unavailable (input v1)")
            s.id=welcome.getLong("session"); require(s.id>0)
            if (BuildConfig.FLIGHT_RECORDER || BuildConfig.HUD_RECORDER) s.state.flightSession=s.id
            flight?.add(FlightKind.SESSION, now(), s.id, s.state.view.epoch, flags=if(s.request.resume) 1 else 0,
                reason=FlightReason.START)
            pcVersion=welcome.optString("receiverVersion").takeIf { it.matches(Regex("[0-9]+[.][0-9]+[.][0-9]+")) } ?: "not reported by this receiver"
            fun trafficMac(field: String): LanWire.PacketMac {
                val started = if (BuildConfig.ART_ENGINEERING) ArtLabTrace.nowUs() else 0L
                val key = Base64.getDecoder().decode(welcome.getString(field))
                welcome.remove(field)
                try {
                    val mac = LanWire.PacketMac(key)
                    if (BuildConfig.ART_ENGINEERING) ArtLabTrace.active?.elapsed(ArtLabTrace.Stage.INPUT_MAC_SETUP, started)
                    return mac
                } finally { key.fill(0) }
            }
            val inputMac = trafficMac("inputKey")
            val feedbackMac = trafficMac("statusKey")
            val port=welcome.getInt("inputPort"); require(port in 1024..65535)
            require(welcome.optInt("auth") == 2) { "This PC needs the persistent-pairing Receiver update" }
            val device = welcome.getString("device")
            val credential = if (s.request.resume) "" else welcome.getString("credential")
            if (!s.alive || current !== s) throw IOException("Cancelled")
            synchronized(connectionGate) {
                if (!s.alive || current !== s) throw IOException("Cancelled")
                val saved = s.request.remember(device, credential)
                // The first record is the last-used PC. No vault update for an identical reconnect.
                if (s.request.resume && !savedPairingUnreadable && remembered.firstOrNull() == saved)
                    return@synchronized
                val records = listOf(saved) + SavedPairing.without(remembered, saved.pin)
                if (records.size > 16) throw IOException("Saved PC limit reached · forget a saved PC first")
                try {
                    // A newly scanned, verified QR explicitly replaces unreadable local trust.
                    if (!s.request.resume && savedPairingUnreadable) vault.forget()
                    vault.save(records)
                    savedPairingUnreadable = false
                } catch (_: Exception) { throw IOException("Could not save trusted PC securely · pair again") }
                remembered = records
            }
            step(s, if (s.usb == null) ConnectionStep.UDP_BIND else ConnectionStep.USB_UDP_BIND)
            val udp = s.udp ?: DatagramSocket().also {
                s.udp = it
                if (!s.alive) throw IOException("Cancelled")
                checkNotNull(s.network).bindSocket(it)
            }
            if (!s.alive) throw IOException("Cancelled")
            udp.connect(s.usb?.endpoint(s.request.endpoint.host, port) ?: InetSocketAddress(s.request.endpoint.host, port))
            if (s.usb?.linkLocal == true) {
                step(s, ConnectionStep.USB_ROUTING)
                s.usb.verifyScope(udp.remoteSocketAddress)
            }
            udp.soTimeout=250
            synchronized(connectionGate) {
                if(current!==s || !s.alive) throw IOException("Cancelled")
                if (s.usb != null)
                    transportReport += "; TCP and UDP pinned; Receiver confirmed USB"
                s.state.connected(now(), welcome.optInt("posture") == 1, movementAuthority = Any())
                s.state.useDigital(s.digitalProtocol && ui?.digital == true, now())
            }
            tls.soTimeout=2500
            step(s,ConnectionStep.INPUT_CHANNEL)
            startDatagrams(s, inputMac, feedbackMac)
            var nextUsbCheck = now()
            val controlReply = JSONObject()
            while (s.alive) {
                if (s.usb != null && now() >= nextUsbCheck) {
                    nextUsbCheck = now() + 500_000
                    if (!usbStillPresent(s)) {
                        step(s, ConnectionStep.USB_LOST)
                        end(s, s.trace.guidance(ConnectionStep.USB_LOST), outcome = PairingOutcome.NETWORK_LOST)
                        break
                    }
                }
                s.step=ConnectionStep.CONTROL_READ
                val tick=frames.read(); val phone2=now(); require(tick.getString("type")=="tick")
                val (command, requestedEpoch) = s.state.controlRequest(snapshot, now())
                s.step=ConnectionStep.CONTROL_WRITE
                frames.write(controlReply.put("phone2",phone2).put("phone3",now()).put("command",command.name).put("request",command.id).put("gyro",command.gyro).put("epoch", requestedEpoch))
                s.step=ConnectionStep.CONTROL_READ
                val ack=frames.read(); require(ack.getString("type")=="ack")
                if (!s.alive || current !== s) break
                if (ConnectionPolicy.receiverClosed(ack.getBoolean("terminal"), ack.getBoolean("armed"),
                        ack.getBoolean("recovering"), ack.optString("closeCause"))) {
                    s.trace.event("Receiver closed the authenticated session")
                    end(s, "Receiver closed on PC. Open it and tap Connect.", LinkStage.RECEIVER_CLOSED)
                    break
                }
                s.state.ack(ControlAck(ack.getBoolean("armed"),ack.getBoolean("ready"),ack.getBoolean("sync"),
                    ack.getLong("epoch"),ack.getLong("command"),ack.getString("reason"),ack.getBoolean("real"),ack.getBoolean("recovering"),ack.getLong("recoveries"), ack.getBoolean("terminal"),
                    ack.optBoolean("postureSuspended")), now(), snapshot)
                val failure = s.state.terminalFailure()
                if (failure != null) {
                    end(s, failure)
                    break
                }
                if (s.disconnectRequested && s.state.view.releaseConfirmed) {
                    end(s, "Disconnected · Tap Reconnect", LinkStage.DISCONNECTED)
                    break
                }
            }
        } catch (error: Exception) {
            if (s.alive) {
                flight?.add(FlightKind.CONTROL, now(), s.id, s.state.view.epoch, a=s.step.ordinal.toLong(),
                    reason=failureReason(error), incident=true)
                if (s.usb != null && !usbStillPresent(s)) step(s, ConnectionStep.USB_LOST)
                s.trace.fail(s.step,error)
                val reason = if (s.step == ConnectionStep.USB_TCP_BIND || s.step == ConnectionStep.USB_UDP_BIND) {
                    when (PairingFailure.socketCode(error)) {
                        "ENOPROTOOPT" -> "This Android kernel lacks IPv4 USB binding. In Receiver, choose USB IPv6 link-local and scan its QR."
                        "EACCES", "EPERM" -> "Android denied IPv4 USB binding. In Receiver, choose USB IPv6 link-local and scan its QR."
                        else -> s.trace.guidance(s.step)
                    }
                } else s.trace.guidance(s.step)
                end(s, reason, timedOut = error is SocketTimeoutException, error = error)
            }
        } finally {
            finishSession(s, s.trace.guidance(s.step), LinkStage.FAILED, "connection teardown")
        }
    }
    private fun usbStillPresent(s: Session) = runCatching {
        checkNotNull(s.usbLookup).find(expected = s.usb) == s.usb &&
            (s.network == null || s.usb?.let(connectivity::usbNetwork) == s.network)
    }.getOrDefault(false)

    private val noInteractiveInput = PhoneSnapshot()
    private fun startDatagrams(s: Session, inputMac: LanWire.PacketMac, feedbackMac: LanWire.PacketMac) {
        val encoder = LanWire.InputEncoder(inputMac, s.buttonProtocol)
        val latestInput = { snapshot }
        val planBuffer = SendPlan(0, false, false)
        val extended = if (s.digitalProtocol) LanWire.InputEncoder(inputMac, true, planBuffer.digitalStorage) else null
        var sequence=0L
        var previousRun: AndroidLatencyTrace.Run? = null
        var previousWake = 0L
        var lastDiagnosticWake = 0L
        s.sender.execute {
            val datagram = DatagramPacket(encoder.bytes, encoder.bytes.size)
            val digitalDatagram = extended?.let { DatagramPacket(it.bytes, it.bytes.size) }
            var lastArtPublication = 0L
            try {
                runPacedUdpSender({ udpRate }, s.wake) send@{ startedNs, dueNs ->
                    val wakeUs = now()
                    if (!s.alive || current !== s) return@send false
                    val beforeReadUs = if (!BuildConfig.MINIMAL_DIAGNOSTICS || BuildConfig.DB11 && latency.active != null) now() else 0L
                    val p = snapshot
                    val time = now()
                    val wakeLateUs = if (dueNs == 0L) -1L else (startedNs - dueNs) / 1000
                    val art = if (BuildConfig.ART_ENGINEERING) ArtLabTrace.active else null
                    if (BuildConfig.ART_ENGINEERING) art?.add(ArtLabTrace.Stage.SENDER_WAKE_LATENESS, wakeUs, wakeLateUs)
                    var submitReturnUs = 0L
                    val nextSequence = sequence + 1
                    var incident: FreshnessDecision? = null
                    val run = latency.active?.takeIf { it.hasRoom }
                    val diagnostics = run?.compact?.input
                    diagnostics?.selected(s.id, time)
                    try {
                        if (!BuildConfig.MINIMAL_DIAGNOSTICS) s.timing.wake(time, p)
                        if (BuildConfig.FLIGHT_RECORDER) {
                            val gap = if(lastDiagnosticWake == 0L) 0 else time-lastDiagnosticWake
                            lastDiagnosticWake = time
                            flight?.add(FlightKind.SENDER_WAKE, time, s.id, s.state.view.epoch, sequence+1,
                                a=gap, b=p.producedUs, c=p.steeringUs, d=p.sensorUs,
                                flags=(if(p.enabled) 1 else 0) or (p.disabledReason.ordinal shl 1),
                                reason=if(gap>35_000) FlightReason.SENDER_LATE else FlightReason.NONE, incident=gap>35_000)
                        }
                        val wakeGap = if (run != null && run === previousRun) time - previousWake else 0L
                        previousRun = run
                        previousWake = time
                        val artPlan = if (BuildConfig.ART_ENGINEERING && art != null) now() else 0L
                        val plan = s.state.planInto(planBuffer, p, time, s.state.lastFeedbackUs, latestInput)
                        if (BuildConfig.ART_ENGINEERING) art?.elapsed(ArtLabTrace.Stage.SENDER_PLAN, artPlan)
                        incident = s.state.senderFreshness
                        if (plan == null) return@send true
                        plan.disconnect?.let { end(s, it); return@send false }
                        val encodeStarted = if (run != null && (!BuildConfig.MINIMAL_DIAGNOSTICS || run.precision != null)) now() else 0L
                        val wireSnapshot = if (plan.withoutInput) noInteractiveInput else p
                        val rateHint = if (plan.armed) udpRate.hintFor(s.maxRateHint) else 0
                        val artEncode = if (BuildConfig.ART_ENGINEERING && art != null) now() else 0L
                        ++sequence
                        var encoded: Long
                        // A concurrent cancellation only prunes actions. Each retry removes at
                        // least one key or drops the extension. Never resample movement or time.
                        while (true) {
                            val packet = if (plan.extended) checkNotNull(extended) else encoder
                            packet.encode(s.id, sequence, plan.epoch, wireSnapshot, time,
                                plan.armed, plan.stop, plan.suspend, plan.buttonInteractive,
                                if (plan.extended) 0L else plan.gameTapUs, plan.postureProof, rateHint)
                            if (BuildConfig.ART_ENGINEERING) art?.elapsed(ArtLabTrace.Stage.PACKET_ENCODING, artEncode)
                            encoded = if (run != null && (!BuildConfig.MINIMAL_DIAGNOSTICS || run.precision != null)) now() else 0L
                            if (s.state.sending(sequence, plan, time)) break
                            if (!plan.reencode) return@send true
                        }
                        if (!s.alive || current !== s) return@send false
                        val start = if (BuildConfig.MINIMAL_DIAGNOSTICS) 0L else now()
                        val planFlags=if (BuildConfig.FLIGHT_RECORDER)
                            (if(plan.armed) 1 else 0) or (if(plan.stop) 16 else 0) or (if(plan.suspend) 32 else 0) else 0
                        flight?.add(FlightKind.INPUT_PLAN, start, s.id, plan.epoch, sequence,
                            a=time, b=p.producedUs, c=p.armGeneration, d=p.recoveryEpoch, flags=planFlags)
                        val flightSocketAt=if (BuildConfig.FLIGHT_RECORDER) now() else 0L
                        flight?.add(FlightKind.INPUT_SEND_START, flightSocketAt, s.id, plan.epoch, sequence,
                            a=time, b=flightSocketAt-start, flags=planFlags)
                        val socketCall = if (run != null) now() else 0L
                        val suspendDecision = if (BuildConfig.MINIMAL_DIAGNOSTICS) null else plan.freshness?.takeIf { it.socket == null }
                        if (suspendDecision != null)
                            suspendDecision.socket = FreshnessSocket(sequence, plan.epoch, now())
                        val artSend = if (BuildConfig.ART_ENGINEERING && art != null) now() else 0L
                        s.udp!!.send(if (plan.extended) checkNotNull(digitalDatagram) else datagram)
                        val submitted = now()
                        if (BuildConfig.ART_ENGINEERING && art != null) {
                            art.add(ArtLabTrace.Stage.SOCKET_SEND, submitted, submitted - artSend)
                            if (plan.armed && !plan.withoutInput && p.publicationId > lastArtPublication) {
                                lastArtPublication = p.publicationId
                                art.add(ArtLabTrace.Stage.FIRST_SNAPSHOT_TO_SEND, artSend, artSend - p.producedUs)
                            }
                        }
                        submitReturnUs = submitted
                        suspendDecision?.let { it.socket = it.socket?.copy(returnedUs = submitted) }
                        if (!BuildConfig.MINIMAL_DIAGNOSTICS) s.timing.sent(start, submitted)
                        flight?.add(FlightKind.INPUT_SEND_END, submitted, s.id, plan.epoch, sequence,
                            a=submitted-flightSocketAt, flags=planFlags, reason=FlightReason.ACCEPTED,
                            incident=submitted-flightSocketAt>25_000)
                        if (run != null && latency.active === run && BuildConfig.MINIMAL_DIAGNOSTICS) {
                            run.precision?.send(s.id, sequence, wireSnapshot, time, encodeStarted, encoded, socketCall, submitted, beforeReadUs)
                            run.compact?.sent(s.id, sequence, submitted, wakeLateUs, submitted - socketCall,
                                plan.armed && !plan.stop && !plan.suspend && !plan.withoutInput)
                        } else if (run != null && latency.active === run && !plan.withoutInput) {
                            val stamp = p.latencyStamp?.takeIf { it.run === run }
                            val source = minOf(p.producedUs, p.steeringUs, if (p.gyro) p.sensorUs else p.producedUs)
                            run.sent(s.id, sequence, stamp, time, wakeGap, encodeStarted, encoded, socketCall, submitted,
                                p.producedUs, source, plan.armed && !plan.stop && !plan.suspend)
                        }
                        diagnostics?.sent(s.id, sequence, time, submitted, wireSnapshot, plan)
                        true
                    } finally {
                        if (incident != null) diagnostics?.incident(s.id, incident, wakeUs, nextSequence, wakeLateUs)
                        if (!BuildConfig.MINIMAL_DIAGNOSTICS) incident?.let { decision ->
                            freshness.preserve(s.id, decision, FreshnessRead(wakeUs, beforeReadUs, time, wakeLateUs, nextSequence),
                                s.senderHistory)
                        }
                        if (!BuildConfig.MINIMAL_DIAGNOSTICS) s.senderHistory.mark(FreshnessMark.SENDER, wakeUs, sequence, time, wakeLateUs,
                            p.publicationId, p.producedUs, p.armGeneration, submitReturnUs)
                        if (BuildConfig.DB11 && submitReturnUs != 0L && latency.active === run)
                            run?.precision?.pace(s.id, sequence, dueNs, startedNs, wakeUs, submitReturnUs, now())
                    }
                }
            } catch (error: Exception) {
                if (s.alive) {
                    latency.active?.compact?.failed(s.id, sequence, now())
                    flight?.add(FlightKind.INPUT_SEND_END, now(), s.id, s.state.view.epoch, sequence,
                        reason=failureReason(error), incident=true)
                    s.trace.fail(ConnectionStep.UDP_SEND, error)
                    end(s, s.trace.guidance(ConnectionStep.UDP_SEND))
                }
            }
        }
        Thread({
            var last=0L
            var lastReceipt=0L
            val buffer=ByteArray(256)
            val datagram = DatagramPacket(buffer, buffer.size) // Larger than a status packet, so truncation cannot pass.
            val feedback = LanWire.FeedbackDecoder(buffer, s.id, feedbackMac)
            while (s.alive) {
                try {
                    datagram.length = buffer.size
                    s.udp!!.receive(datagram)
                    val run = latency.active
                    val receipt = now() // Preview already stamps the socket boundary even when detailed capture is off.
                    val valid = feedback.decode(datagram.offset, datagram.length)
                    if (BuildConfig.ART_ENGINEERING) ArtLabTrace.active?.elapsed(ArtLabTrace.Stage.FEEDBACK_AUTHENTICATION, receipt)
                    if(!valid) {
                        flight?.add(FlightKind.FEEDBACK_VALIDATED, now(), s.id, s.state.view.epoch,
                            a=receipt, reason=FlightReason.AUTHENTICATION)
                        continue
                    }
                    val validated=if (BuildConfig.FLIGHT_RECORDER || run != null && !BuildConfig.MINIMAL_DIAGNOSTICS) now() else 0L
                    val epoch=if (BuildConfig.FLIGHT_RECORDER) s.state.view.epoch else 0L
                    if (feedback.sequence<=last || !s.alive || current!==s) {
                        flight?.add(FlightKind.FEEDBACK_RECEIPT, receipt, s.id, epoch, feedback.echoed,
                            feedback.sequence, a=feedback.sentUs, b=feedback.receivedUs, c=feedback.echoedUs, flags=feedback.flags)
                        flight?.add(FlightKind.FEEDBACK_VALIDATED, validated, s.id, epoch, feedback.echoed,
                            feedback.sequence, a=validated-receipt, flags=feedback.flags,
                            reason=if(feedback.sequence<=last) FlightReason.DUPLICATE else FlightReason.SESSION_CHANGED)
                        continue
                    }
                    val previous=if (BuildConfig.FLIGHT_RECORDER) last else 0L
                    last=feedback.sequence; val time=now()
                    s.state.feedback(feedback.echoed,feedback.flags,time,feedback.sequence,receipt,feedback.receivedUs,feedback.sentUs,feedback.echoedUs)
                    if (BuildConfig.ART_ENGINEERING) ArtLabTrace.active?.elapsed(ArtLabTrace.Stage.FEEDBACK_STATE, time)
                    val processed=if (BuildConfig.FLIGHT_RECORDER || run != null) now() else 0L
                    run?.event(AndroidLatencyTrace.Event.feedback, s.id, feedback.sequence, receipt,
                        validated, processed, feedback.echoed, feedback.flags)
                    if (!BuildConfig.MINIMAL_DIAGNOSTICS) s.timing.feedback(time,feedback.echoedUs,feedback.receivedUs,feedback.sentUs)
                    flight?.add(FlightKind.FEEDBACK_RECEIPT, receipt, s.id, epoch, feedback.echoed,
                        feedback.sequence, a=feedback.sentUs, b=feedback.receivedUs, c=feedback.echoedUs, flags=feedback.flags)
                    if (BuildConfig.FLIGHT_RECORDER) {
                        val gap=if(lastReceipt==0L) 0 else receipt-lastReceipt
                        lastReceipt=receipt
                        flight?.add(FlightKind.FEEDBACK_VALIDATED, processed, s.id, epoch, feedback.echoed,
                            feedback.sequence, a=validated-receipt, b=processed-time, c=gap,
                            d=if(previous==0L) 0 else feedback.sequence-previous-1, flags=feedback.flags,
                            reason=if(gap>120_000) FlightReason.FEEDBACK_GAP else FlightReason.ACCEPTED,
                            incident=gap>120_000)
                    }
                } catch (_: SocketTimeoutException) { /* return feedback is diagnostic; PC owns forward-source expiry */ }
                catch (error: Exception) {
                    if (s.alive) {
                        flight?.add(FlightKind.FEEDBACK_VALIDATED, now(), s.id, s.state.view.epoch,
                            reason=failureReason(error), incident=true)
                        s.trace.fail(ConnectionStep.UDP_FEEDBACK, error)
                        end(s, s.trace.guidance(ConnectionStep.UDP_FEEDBACK))
                    }
                    break
                }
            }
        },"DriveBenchFeedback").start()
    }
}
