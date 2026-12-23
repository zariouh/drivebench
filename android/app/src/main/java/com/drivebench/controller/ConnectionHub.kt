package com.drivebench.controller

import android.annotation.SuppressLint
import android.content.Context
import android.os.AsyncTask
import android.view.Gravity
import android.view.View
import android.widget.*
import android.widget.LinearLayout.VERTICAL
import android.widget.LinearLayout.HORIZONTAL
import androidx.core.content.edit
import androidx.core.view.isGone

/** In-window, event-driven picker. No networking, credential storage or discovery lookup on open. */
@SuppressLint("ViewConstructor")
@Suppress("DEPRECATION")
internal class ConnectionHub(context: Context, private val link: PhoneLink,
    private val connect: (String, ConnectionTransport, ReconnectRoute?) -> Unit, private val action: (ConnectionMenuAction) -> Unit, private val paste:(String)->Unit) : FrameLayout(context) {
    var onDismiss: (() -> Unit)? = null
    private val shell = ConnectionSheetShell(context)
    private var padBounds: ConnectionSheetGeometry.Pads? = null

    fun setPadBounds(bounds: ConnectionSheetGeometry.Pads?) {
        if (padBounds == bounds) return
        padBounds = bounds
        requestLayout()
    }
    private val header = LinearLayout(context).apply { gravity = Gravity.CENTER_VERTICAL }
    private val heading = HubV2Style.label(context,"Your computers",22f,600,HubV2Style.text)
    private val list = LinearLayout(context).apply { orientation = VERTICAL }
    private val primary = LinearLayout(context).apply { orientation = VERTICAL }
    private val listScroll = ScrollView(context).apply {
        addView(primary);isFillViewport=false;isVerticalScrollBarEnabled=false
    }
    private val footer = LinearLayout(context).apply { orientation=VERTICAL }
    private val railScroll=ScrollView(context).apply {
        addView(footer);isFillViewport=false;isVerticalScrollBarEnabled=false
    }
    private val mainArea=HubWorkspace(context,listScroll,railScroll)
    private val refreshAction=HubV2Style.action(context,"Refresh","refresh"){refreshDiscovery()}
    private val pairAction=HubV2Style.action(context,"Pair new PC","plus",true){showPairing()}
    private val endSession = HubV2Style.button(context, "Disconnect") {
        ConnectionMenuAction.sessionAction(link.view)?.let(action)
    }.apply { setTextColor(HubV2Style.danger) }
    private val page = FrameLayout(context)
    private val back=HubV2Style.icon(context,"back","Back"){goBack()}.apply{visibility=GONE}
    private val failureActions=LinearLayout(context).apply{visibility=GONE;gravity=Gravity.START or Gravity.CENTER_VERTICAL}
    private val discoveryStatus = HubV2Style.label(context,"Looking nearby…",13f).apply { minimumHeight=dp(HubV2Style.TOUCH_TARGET) }
    private val progress = HubV2Style.label(context,"",14f)
    private val empty = HubV2Style.label(context,"No saved computers\nPair your PC to start driving.",15f)
    private var pairing = false
    private var overlay:FrameLayout? = null
    private data class ActionPage(val title:String,val scroll:ScrollView)
    private val actionPages=ArrayDeque<ActionPage>()
    private data class Row(val box: LinearLayout, val connect: Button, val transport: TextView, val arrow: View, val menu: View, var route: ReconnectRoute? = null)
    private val rows = linkedMapOf<String, Row>()
    private var found = emptyList<DiscoveredPc>()
    private var names = emptyMap<String, String>()
    private var aliases = emptyMap<String, String>()
    private var view = link.view
    private var selected: String? = link.connectedPcPin?.lowercase()
    private var signature: Any? = null
    private var open = true
    private var browsing = false
    private var refreshing = false
    private val finishRefresh = Runnable { refreshing = false; render() }
    private fun cancelRefreshPresentation() {
        removeCallbacks(finishRefresh)
        refreshing = false
    }
    private var wifiStatus = ""
    private var selectedTransport: ConnectionTransport? = null
    private var busy = false
    private var localError:String?=null
    private var buildPending = false
    private val buildMore = Runnable { buildPending = false; signature = null; render() }

    private val usbDiscovery = SavedUsbDiscovery(context, { link.savedComputers }) { render() }

    private val discovery: Lazy<LocalPcDiscovery> = lazy(LazyThreadSafetyMode.NONE) {
        LocalPcDiscovery(context, { link.trustedPins }) { pcs, message ->
            found = pcs
            wifiStatus = message
            render()
            // Public labels only, bounded to saved identities. Disk work uses the shared platform executor.
            val labels = pcs.filter { it.identity in link.trustedPins }.associate { it.identity to it.name }
            if (labels.any { names[it.key] != it.value }) background(management = false) {
                val prefs = context.applicationContext.getSharedPreferences("hub-pc-labels", Context.MODE_PRIVATE)
                prefs.edit { (names + labels).filterKeys { it in link.trustedPins }.forEach { (id, name) -> putString(id, name) } }
                labels
            }
        }
    }
    init {
        setBackgroundColor(Palette.scrim); isClickable=true
        header.addView(back)
        header.addView(heading,LinearLayout.LayoutParams(0,-2,1f))
        val close = HubV2Style.icon(context, "close", "Close connection hub") { dismiss() }
        shell.assemble(header, close)
        shell.content.addView(mainArea,FrameLayout.LayoutParams(-1,-1))
        primary.addView(list,LinearLayout.LayoutParams(-1,-2))
        footer.addView(endSession,LinearLayout.LayoutParams(-1,-2))
        footer.addView(pairAction,LinearLayout.LayoutParams(-1,-2))
        footer.addView(refreshAction,LinearLayout.LayoutParams(-1,-2).apply{topMargin=dp(HubV2Style.RAIL_GAP)})
        footer.addView(discoveryStatus,LinearLayout.LayoutParams(-1,-2).apply{topMargin=dp(HubV2Style.RAIL_GAP)})
        shell.content.addView(page,FrameLayout.LayoutParams(-1,-1));page.visibility=GONE
        primary.addView(progress,LinearLayout.LayoutParams(-1,-2).apply{topMargin=dp(HubV2Style.GAP)})
        failureActions.addView(HubV2Style.button(context,"Retry connection"){selected?.let { retry(it) }},LinearLayout.LayoutParams(0,-2,1f))
        failureActions.addView(HubV2Style.button(context,"View details"){
            val id=selected
            if(id!=null && link.savedPc(id)!=null) details(id) else modal("Connection help",context.getString(R.string.connection_steps))
        },LinearLayout.LayoutParams(0,-2,1f))
        primary.addView(failureActions,LinearLayout.LayoutParams(-1,-2))

        addView(shell,LayoutParams(-1,-2,Gravity.BOTTOM or Gravity.CENTER_HORIZONTAL).apply{bottomMargin=dp(4)})
        background(management=false){
            val prefs=context.applicationContext.getSharedPreferences("hub-pc-labels",Context.MODE_PRIVATE)
            val cached=link.trustedPins.mapNotNull { id->prefs.getString(id,null)?.let{id to it} }.toMap()
            val local=link.trustedPins.mapNotNull { id->prefs.getString("nickname-"+id,null)?.let{id to it} }.toMap()
            post{if(open){aliases=local;signature=null;render()}}
            cached
        }
        empty.apply {
            setPadding(dp(14), dp(16), dp(14), dp(16))
            background = HubV2Style.shape(context, HubV2Style.menu, 16, true)
            setCompoundDrawablesRelativeWithIntrinsicBounds(HubV2Style.Glyph(context, "pc"), null, null, null)
            compoundDrawablePadding = dp(12)
        }
        list.addView(empty)
        render()
    }
    private fun dp(n:Int)=HubV2Style.dp(context,n)
    override fun onMeasure(w:Int,h:Int){
        val usableWidth=(MeasureSpec.getSize(w)-paddingLeft-paddingRight).coerceAtLeast(1)
        val usableHeight=(MeasureSpec.getSize(h)-paddingTop-paddingBottom).coerceAtLeast(1)
        val size = ConnectionSheetGeometry.fit(usableWidth, usableHeight,
            resources.displayMetrics.density, padBounds, paddingLeft, paddingTop)
        (shell.layoutParams as LayoutParams).apply{
            width=size.width;height=size.height;bottomMargin=size.bottomGap
        }
        // Android measures weighted content only after the shared header/support slots.
        // Child scroll viewports must use that actual remaining space, never the outer sheet height.
        super.onMeasure(w,h)
    }
    override fun onAttachedToWindow() { super.onAttachedToWindow(); updateBrowsing() }
    override fun onDetachedFromWindow() { shutdown(); super.onDetachedFromWindow() }
    private fun updateBrowsing() {
        val shouldBrowse = open && isAttachedToWindow && view.offlinePractice && !busy && !pairing && actionPages.isEmpty()
        if (shouldBrowse == browsing) return
        browsing = shouldBrowse
        if (shouldBrowse) {
            discovery.value.start()
            usbDiscovery.start()
        } else {
            cancelRefreshPresentation()
            discovery.value.stop()
            usbDiscovery.stop()
            found = emptyList()
            wifiStatus = ""
        }
    }

    private fun updateDiscoveryStatus(hasRoute: Boolean) {
        val status = when {
            view.connected -> "Connected via ${link.transport.label}"
            !view.offlinePractice -> "Connecting via ${link.transport.label}…"
            hasRoute -> "Tap a computer to connect."
            link.savedComputers.isEmpty() -> ""
            wifiStatus.startsWith("Looking") -> "Looking for your computers…"
            wifiStatus.contains("restricted", true) || wifiStatus.contains("unavailable", true) ->
                "Couldn’t search Wi-Fi. Tap a saved computer for more options."
            else -> "Check Wi-Fi or USB tethering, then tap Refresh."
        }
        discoveryStatus.isGone = status.isEmpty()
        if (discoveryStatus.text != status) discoveryStatus.text = status
    }

    fun update(next: LinkView) {
        view = next
        if (selected == null && next.connected) selected = link.connectedPcPin?.lowercase()
        val message=localError?:if(next.stage==LinkStage.FAILED)next.reason else if(next.connected) "Controls stay neutral while this hub is open." else if(!next.offlinePractice)next.reason else ""
        if(progress.text!=message)progress.text=message
        progress.visibility=if(message.isEmpty()||pairing||actionPages.isNotEmpty())GONE else VISIBLE
        failureActions.visibility=if(!pairing && actionPages.isEmpty() && next.stage==LinkStage.FAILED)VISIBLE else GONE
        failureActions.getChildAt(0).visibility=if(SheetContentPolicy.canRetry(next,selected,link.trustedPins))VISIBLE else GONE
        updateBrowsing()
        render()
    }

    private fun routeFor(pin: String) =
        HubDirectory.preferredRoute(pin, usbDiscovery.route(pin), found)

    private fun render() {
        if (!open || refreshing) return
        val saved = link.savedComputers
        val model = saved.map { pc -> pc.pin.lowercase().let { it to routeFor(it) } }
        updateDiscoveryStatus(model.any { it.second != null })
        val authenticated = if (view.connected) link.connectedPcPin?.lowercase() else null
        val next = listOf(model, names, aliases, found, selected, authenticated, view.stage, view.connected, busy, link.transport)
        if (signature == next) return
        signature = next
        val ids = model.map { it.first }.toSet()
        rows.keys.filter { it !in ids }.toList().forEach { id -> list.removeView(rows.remove(id)?.box) }
        empty.visibility = if (saved.isEmpty()) VISIBLE else GONE
        val emptyCopy=SheetContentPolicy.emptyText(view)
        if(empty.text!=emptyCopy)empty.text=emptyCopy
        val buildId = model.firstOrNull { it.first !in rows }?.first
        var deferred = false
        model.forEachIndexed { index, (id, route) ->
            if (id !in rows && id != buildId) { deferred = true; return@forEachIndexed }
            val row = rows.getOrPut(id) {
                val target = dp(HubV2Style.TOUCH_TARGET)
                val verticalInset = dp(HubV2Style.ROW_INSET)
                val box = LinearLayout(context).apply {
                    gravity = Gravity.CENTER_VERTICAL
                    minimumHeight = dp(64)
                    setPadding(dp(4), verticalInset, dp(4), verticalInset)
                }
                val pick = HubV2Style.button(context, "") { this@ConnectionHub.pick(id) }.apply {
                    gravity = Gravity.START or Gravity.CENTER_VERTICAL
                    setPadding(paddingLeft, verticalInset, paddingRight, verticalInset)
                    val glyph = HubV2Style.Glyph(context, "pc").apply { setBounds(0, 0, dp(26), dp(26)) }
                    setCompoundDrawablesRelative(glyph, null, null, null)
                    compoundDrawablePadding = dp(12)
                }
                val badge = HubV2Style.label(context, "", 12f, 600).apply {
                    setPadding(dp(8), dp(4), dp(8), dp(4))
                    background = HubV2Style.shape(context, HubV2Style.menu, 12, true)
                    importantForAccessibility = IMPORTANT_FOR_ACCESSIBILITY_NO
                    maxLines = 1
                }
                val menu = HubV2Style.icon(context, "more", "Computer actions") { menu(id) }
                val arrow = HubV2Style.icon(context, "chevron", "Open this computer") { this@ConnectionHub.pick(id) }
                box.addView(pick, LinearLayout.LayoutParams(0, -2, 1f))
                box.addView(badge, LinearLayout.LayoutParams(-2, -2))
                box.addView(menu, LinearLayout.LayoutParams(target, target))
                box.addView(arrow, LinearLayout.LayoutParams(target, target))
                box.setOnClickListener { pick(id) }
                list.addView(box, LinearLayout.LayoutParams(-1, -2).apply { bottomMargin = dp(HubV2Style.GAP) })
                Row(box, pick, badge, arrow, menu)
            }
            row.route = route
            val name = aliases[id] ?: names[id] ?: found.firstOrNull { it.identity == id }?.name ?: "My computer ${index + 1}"
            val incompatible = route == null && found.any { it.identity == id && !it.compatible }
            val status = HubDirectory.status(view, selected == id, authenticated == id, route != null, false, !incompatible)
            val transport = when {
                authenticated == id || selected == id && !view.offlinePractice -> link.transport
                else -> route?.transport
            }
            val detail = when (status) {
                HubDirectory.Status.AVAILABLE -> "Available"
                HubDirectory.Status.UNKNOWN -> "Saved · Not found"
                HubDirectory.Status.CHECKING -> "Connecting…"
                else -> status.label
            }
            row.transport.isGone = transport == null
            if (row.transport.text != transport?.label.orEmpty()) row.transport.text = transport?.label.orEmpty()
            val description = if (transport == null) "$name, $detail" else "$name, ${transport.label}, $detail"
            if (row.connect.contentDescription != description) row.connect.contentDescription = description
            val label = context.getString(R.string.hub_computer_row, name, "• $detail")
            if (row.connect.text.toString() != label) row.connect.text = android.text.SpannableString(label).apply {
                setSpan(android.text.style.AbsoluteSizeSpan(android.util.TypedValue.applyDimension(android.util.TypedValue.COMPLEX_UNIT_SP,17f,resources.displayMetrics).toInt()), 0, name.length, 0)
                if(android.os.Build.VERSION.SDK_INT>=28){
                    setSpan(android.text.style.TypefaceSpan(HubV2Style.type(600)),0,name.length,0)
                    setSpan(android.text.style.TypefaceSpan(HubV2Style.type(400)),name.length,label.length,0)
                }
                setSpan(android.text.style.RelativeSizeSpan(.93f),name.length,label.length,0)
                val dot = name.length + 1
                setSpan(android.text.style.ForegroundColorSpan(HubV2Style.muted), dot, label.length, 0)
                val dotColor = when (status) {
                    HubDirectory.Status.AVAILABLE -> HubV2Style.availabilityGreen
                    HubDirectory.Status.CONNECTED -> HubV2Style.accent
                    HubDirectory.Status.FAILED -> HubV2Style.danger
                    else -> HubV2Style.muted
                }
                setSpan(android.text.style.ForegroundColorSpan(dotColor), dot, dot + 1, 0)
            }
            row.connect.isEnabled = HubDirectory.canConnect(view, busy, true)
            row.menu.isEnabled = !busy
            row.arrow.isEnabled = row.connect.isEnabled
            val active=selected==id && (!view.offlinePractice || view.stage==LinkStage.FAILED)
            if (row.box.background == null || row.box.isActivated != active) {
                row.box.isActivated = active
                row.box.background = HubV2Style.rowBackground(context, active)
            }
        }
        if (deferred && !buildPending) { buildPending = true; postOnAnimation(buildMore) }
        val session = ConnectionMenuAction.sessionAction(view)
        endSession.isGone = session == null
        if (session != null) endSession.setText(session.label)
        refreshAction.isGone = session != null
        pairAction.isGone = session != null
        refreshAction.isEnabled=view.offlinePractice && !busy
        pairAction.isEnabled=view.offlinePractice && !busy
    }
    private fun pick(id: String) {
        if (!HubDirectory.canConnect(view, busy, true)) return
        val displayed = rows[id]?.route
        if (displayed != null && displayed == routeFor(id)) connectTo(id, displayed.transport, displayed)
        else details(id)
    }

    private fun retry(id: String) {
        val transport = selectedTransport.takeIf { selected == id }
        val route = routeFor(id)
        if (route != null && (transport == null || route.transport == transport)) {
            connectTo(id, route.transport, route)
        } else {
            details(id)
        }
    }

    private fun connectTo(id: String, transport: ConnectionTransport, route: ReconnectRoute? = null) {
        if (!HubDirectory.canConnect(view, busy, true)) return
        selected = id
        selectedTransport = transport
        localError = null
        try { connect(id, transport, route); update(link.view) }
        catch (_: Exception) { progress.text = context.getString(R.string.hub_retry_error) }
    }
    private fun modal(title:String, body:String=""):LinearLayout {
        closeMenu()
        val box=LinearLayout(context).apply{orientation=VERTICAL;setPadding(0,dp(HubV2Style.GAP),0,dp(HubV2Style.GAP))}
        if(body.isNotEmpty())box.addView(HubV2Style.label(context,body,15f))
        val scroll=ScrollView(context).apply{addView(box)}
        actionPages.lastOrNull()?.scroll?.visibility=GONE
        actionPages.addLast(ActionPage(title,scroll))
        shell.content.addView(scroll,FrameLayout.LayoutParams(-1,-1))
        syncPage()
        return box
    }
    private fun closeMenu(){overlay?.let{removeView(it)};overlay=null}
    private fun closeOverlay(){
        if(overlay!=null){closeMenu();return}
        actionPages.removeLastOrNull()?.scroll?.let{shell.content.removeView(it)}
        syncPage()
    }
    private fun syncPage(){
        val action=actionPages.lastOrNull()
        mainArea.visibility=if(action==null&&!pairing)VISIBLE else GONE
        page.visibility=if(action==null&&pairing)VISIBLE else GONE
        action?.scroll?.visibility=VISIBLE
        back.visibility=if(pairing||action!=null)VISIBLE else GONE
        heading.text=action?.title?:context.getString(if(pairing)R.string.hub_v2_pair else R.string.hub_v2_computers)
        update(link.view)
    }
    private fun menu(id:String){
        val anchor=rows[id]?.menu?:return
        if (!view.offlinePractice) { details(id); return }
        closeMenu()
        val shade=FrameLayout(context).apply{isClickable=true;setOnClickListener{closeOverlay()}}
        val box=LinearLayout(context).apply{orientation=VERTICAL;background=HubV2Style.shape(context,HubV2Style.menu,12,true);setPadding(dp(8),dp(8),dp(8),dp(8));isClickable=true}
        box.addView(HubV2Style.label(context,aliases[id]?:names[id]?:"Saved computer",13f,600))
        val retrying = view.stage == LinkStage.FAILED && selected == id
        listOf(if (retrying) "Retry" else "Connect","Rename","Connection details","Forget computer").forEachIndexed{i,label->
            if (i == 0 && routeFor(id) == null) return@forEachIndexed
            box.addView(HubV2Style.button(context,label){closeOverlay();when(i){0->if (retrying) retry(id) else pick(id);1->rename(id);2->details(id);3->confirmForget(id)}}.apply{
                gravity=Gravity.START or Gravity.CENTER_VERTICAL;isEnabled=i==2 || (view.offlinePractice && !busy)
                val glyph=HubV2Style.Glyph(context,listOf("refresh","edit","info","trash")[i]).apply{setBounds(0,0,dp(18),dp(18))}
                setCompoundDrawablesRelative(glyph,null,null,null);compoundDrawablePadding=dp(10)
                if(i==3)setTextColor(HubV2Style.danger)
            })
        }
        val mw=minOf(dp((264*resources.configuration.fontScale.coerceIn(1f,1.6f)).toInt()),width-paddingLeft-paddingRight-dp(24));val mh=height-paddingTop-paddingBottom-dp(24)
        box.measure(MeasureSpec.makeMeasureSpec(mw,MeasureSpec.EXACTLY),MeasureSpec.makeMeasureSpec(mh,MeasureSpec.AT_MOST))
        val scroll=ScrollView(context).apply{addView(box)}
        val at=IntArray(2);val origin=IntArray(2);anchor.getLocationInWindow(at);getLocationInWindow(origin)
        val position=HubMenuGeometry.place(width,height,at[0]-origin[0]+anchor.width,at[1]-origin[1],mw,minOf(box.measuredHeight,mh),maxOf(dp(12),paddingLeft,paddingRight,paddingTop,paddingBottom))
        shade.addView(scroll,LayoutParams(mw,minOf(box.measuredHeight,mh)).apply{leftMargin=position.x;topMargin=position.y})
        overlay=shade;addView(shade,LayoutParams(-1,-1))
    }
    private fun details(id:String){
        val pc=link.savedPc(id)?:return
        val alternateWifi = if (usbDiscovery.route(id) != null)
            found.firstOrNull { it.identity == id }?.wifiRoute() else null
        val name = aliases[id] ?: names[id] ?: rows[id]?.connect?.text?.toString()?.substringBefore('\n') ?: "Saved computer"
        val box = modal("Connection details", name + if (link.connectedPcPin.equals(id,true)) " · Connected via ${link.transport.label}" else "")
        val technical = HubV2Style.label(context,
            "Saved Wi-Fi address: ${pc.wifiEndpoint ?: "None"}\nSaved USB address: ${pc.usbEndpoint ?: "None"}\n" +
                "Identity fingerprint: ${pc.pin}", 13f).apply { visibility=GONE; setTextIsSelectable(true) }
        if (view.offlinePractice) {
            if (alternateWifi != null)
                box.addView(HubV2Style.button(context, "Connect via Wi-Fi") {
                    closeOverlay()
                    connectTo(id, ConnectionTransport.WIFI, alternateWifi)
                })
            for (transport in ConnectionTransport.entries) if (pc.endpoint(transport) != null)
                box.addView(HubV2Style.button(context, "Try saved ${transport.label}") {
                    closeOverlay()
                    connectTo(id, transport)
                })
            box.addView(HubV2Style.button(context, "Change saved Wi-Fi address") { editAddress(id) })
        }
        box.addView(HubV2Style.button(context, "Technical details") {
            technical.isGone = !technical.isGone
        })
        box.addView(technical)
    }
    private fun editAddress(id:String){
        val saved=link.savedPc(id)?:return
        val field=EditText(context).apply{setText(saved.wifiEndpoint?.host.orEmpty());setTextColor(HubV2Style.text);setSingleLine();inputType=android.text.InputType.TYPE_CLASS_PHONE}
        val box=modal("Change saved Wi-Fi address","Enter the local Wi-Fi address of your PC. Your pairing will stay the same.");box.addView(field)
        box.addView(HubV2Style.button(context,"Save address",true){
            try{val address=SavedPairing.wifiAddress(saved,field.text.toString()).host;closeOverlay();background{link.changeSavedAddress(id,address);emptyMap()}}
            catch(_:IllegalArgumentException){field.error="Enter a local IPv4 address"}
        })
    }
    private fun rename(id:String){
        val field=EditText(context).apply{setText(aliases[id]?:names[id].orEmpty());setTextColor(HubV2Style.text);setSingleLine();filters=arrayOf(android.text.InputFilter.LengthFilter(48))}
        val box=modal("Rename computer","This name is only used on this phone.");box.addView(field)
        box.addView(HubV2Style.button(context,"Save nickname",true){
            val value=field.text.toString().filter{!it.isISOControl()&&Character.getType(it)!=Character.FORMAT.toInt()}.trim().take(48)
            if(value.isBlank()){field.error="Enter a computer name";return@button}
            closeOverlay();background{
                context.applicationContext.getSharedPreferences("hub-pc-labels",Context.MODE_PRIVATE).edit{putString("nickname-"+id,value)}
                post{if(open)aliases=aliases+(id to value)};emptyMap()
            }
        })
    }
    private fun confirmForget(id:String){
        val name = aliases[id] ?: names[id] ?: "this computer"
        val box=modal("Forget $name?","You’ll need to pair again to reconnect. This won’t remove the phone from your PC.")
        box.addView(HubV2Style.button(context,"Cancel"){closeOverlay()})
        box.addView(HubV2Style.button(context,"Forget PC"){
            closeOverlay();background{link.forgetPc(id);context.applicationContext.getSharedPreferences("hub-pc-labels",Context.MODE_PRIVATE).edit{remove(id);remove("nickname-"+id)};emptyMap()}
        }.apply{setTextColor(HubV2Style.danger)})
    }
    private fun showPairing(){
        if(!view.offlinePractice||busy)return
        closeMenu();pairing=true
        if (page.childCount == 0) {
            val body = HubPairingSteps(context)
            val scan = HubV2Style.action(context, "Scan QR code", "scanner") {
                action(ConnectionMenuAction.SCAN)
            }.apply {
                minimumHeight = dp(144)
                background = android.graphics.drawable.RippleDrawable(
                    android.content.res.ColorStateList.valueOf(Palette.ripple),
                    HubV2Style.shape(context, Palette.inset, 16).apply {
                        setStroke(dp(2), Palette.accent, dp(8).toFloat(), dp(5).toFloat())
                    }, null)
            }
            body.addView(scan)
            body.addView(LinearLayout(context).apply {
                orientation = VERTICAL
                setPadding(dp(16), dp(8), dp(8), dp(8))
                addView(HubV2Style.label(context, "On your PC", 16f, 600, Palette.hubText))
                addView(HubV2Style.label(context, "Open DriveBench Receiver, select Wi-Fi / LAN or Direct USB, then choose Pair a phone. The QR code expires in 60 seconds.", 13f))
                addView(HubV2Style.label(context, "On your phone", 16f, 600, Palette.hubText).apply {
                    setPadding(0, dp(12), 0, 0)
                })
                addView(HubV2Style.label(context, "Use the same Wi-Fi network as your PC, or connect a data cable and enable USB tethering. Then scan the code.", 13f))
                addView(HubV2Style.action(context, "Paste pairing code instead", "clipboard") { pasteCode() },
                    LinearLayout.LayoutParams(-1, -2).apply { topMargin = dp(10) })
            })
            page.addView(ScrollView(context).apply {
                isFillViewport = true
                addView(body)
            }, FrameLayout.LayoutParams(-1, -1))
        }
        syncPage()
    }
    private fun refreshDiscovery() {
        if (!browsing) return
        // Coalesce transient empty results from restarting both scans. Only presentation
        // waits: pick() still checks the live route. Repeated taps cannot extend the wait.
        if (!refreshing) {
            refreshing = true
            postDelayed(finishRefresh, 350L)
        }
        found = emptyList()
        discovery.value.stop()
        discovery.value.start()
        usbDiscovery.refresh()
    }

    private fun pasteCode(){
        val field=EditText(context).apply{hint="drivebench://pair?…";setTextColor(HubV2Style.text);maxLines=4}
        val box=modal("Paste pairing code","Copy the invitation from Receiver’s current pairing window.");box.addView(field)
        box.addView(HubV2Style.button(context,"Connect securely",true){
            val value=field.text.toString()
            try { link.parseInvitation(value) } catch (_: Exception) {
                field.error = "Enter a valid current DriveBench pairing invitation"
                return@button
            }
            closeOverlay();goBack();paste(value)
        })
    }
    fun goBack(){
        if(overlay!=null||actionPages.isNotEmpty()){closeOverlay();return}
        if(pairing){pairing=false;signature=null;syncPage()}else dismiss()
    }

    private fun background(management: Boolean = true, work: () -> Map<String, String>) {
        if (management) { busy = true; localError=null; update(link.view) }
        AsyncTask.THREAD_POOL_EXECUTOR.execute {
            val result = runCatching(work)
            post {
                if (!open) return@post
                if (management) busy = false
                result.onSuccess { names = names + it }.onFailure { localError = context.getString(R.string.hub_storage_error) }
                signature = null
                update(link.view)
            }
        }
    }
    private fun shutdown() {
        if (discovery.isInitialized()) {
            discovery.value.stop()
        }
        usbDiscovery.stop()
        browsing = false
        cancelRefreshPresentation()
        removeCallbacks(buildMore)
        buildPending = false
        closeMenu()
        actionPages.forEach { shell.content.removeView(it.scroll) }
        actionPages.clear()
    }
    fun dismiss() { if (open) { open = false; shutdown(); onDismiss?.invoke() } }
}
