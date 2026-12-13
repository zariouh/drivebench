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

/** In-window picker. Discovery has the lifetime of its visible directory. */
@SuppressLint("ViewConstructor")
@Suppress("DEPRECATION")
internal class ConnectionHub(context: Context, private val link: PhoneLink,
    private val connect: (DiscoveredPc) -> Unit, private val action: (ConnectionMenuAction) -> Unit, private val paste:(String)->Unit) : FrameLayout(context) {
    var onDismiss: (() -> Unit)? = null
    private val shell = ConnectionSheetShell(context)
    private var padBounds: ConnectionSheetGeometry.Pads? = null

    fun setPadBounds(bounds: ConnectionSheetGeometry.Pads?) {
        if (padBounds == bounds) return
        padBounds = bounds
        requestLayout()
    }
    private val header = LinearLayout(context).apply { gravity = Gravity.CENTER_VERTICAL }
    private val heading = HubV2Style.label(context,"Your computers",24f,600,HubV2Style.text)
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
    private var pairBody:LinearLayout?=null
    private var pairActions:HubPairingActions?=null
    private val page = FrameLayout(context)
    private val back=HubV2Style.icon(context,"back","Back"){goBack()}.apply{visibility=GONE}
    private val failureActions=LinearLayout(context).apply{visibility=GONE;gravity=Gravity.START or Gravity.CENTER_VERTICAL}
    private val discoveryStatus = HubV2Style.label(context,"Looking nearby…",13f).apply { minimumHeight=dp(HubV2Style.TOUCH_TARGET) }
    private val progress = HubV2Style.label(context,"",14f)
    private val empty = HubV2Style.label(context,"Your computer belongs here.\nPair once with a QR code. Next time, tap its name to connect.",15f)
    private var pairing = false
    private var overlay:FrameLayout? = null
    private data class ActionPage(val title:String,val scroll:ScrollView)
    private val actionPages=ArrayDeque<ActionPage>()
    private data class Row(val box: LinearLayout, val connect: Button, val chevron: View, val menu: View)
    private val rows = linkedMapOf<ConnectionRowKey, Row>()
    private var wifi = emptyList<DiscoveredPc>()
    private var usb = emptyList<DiscoveredPc>()
    private val found get() = wifi + usb
    private var names = emptyMap<String, String>()
    private var aliases = emptyMap<String, String>()
    private var view = link.view
    private var selected: ConnectionRowKey? = link.connectedPcPin?.lowercase()?.let { ConnectionRowKey(it, link.transport) }
    private data class RenderInputs(val saved: List<TrustedPc>, val wifi: List<DiscoveredPc>, val usb: List<DiscoveredPc>,
        val selected: ConnectionRowKey?, val stage: LinkStage, val connected: Boolean, val busy: Boolean) {
        fun matches(saved: List<TrustedPc>, wifi: List<DiscoveredPc>, usb: List<DiscoveredPc>,
            selected: ConnectionRowKey?, stage: LinkStage, connected: Boolean, busy: Boolean) =
            this.saved === saved && this.wifi === wifi && this.usb === usb && this.selected == selected &&
                this.stage == stage && this.connected == connected && this.busy == busy
    }
    private var rendered: RenderInputs? = null
    private var open = true
    private var browsing = false
    private var checkingDiscovery = false
    private var busy = false
    private var localError:String?=null
    private var buildPending = false
    private val buildMore = Runnable { buildPending = false; rendered = null; render() }

    private val discovery: Lazy<LocalPcDiscovery> = lazy(LazyThreadSafetyMode.NONE) {
        LocalPcDiscovery(context, { link.trustedPins }) { pcs, message ->
            wifi = pcs
            checkingDiscovery = message.startsWith("Looking")
            updateDiscoveryStatus()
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
    private val wired = lazy(LazyThreadSafetyMode.NONE) {
        WiredPcDiscovery(context, link) { pcs ->
            if (pcs != usb) {
                usb = pcs
                updateDiscoveryStatus()
                render()
            }
        }
    }

    private fun updateDiscoveryStatus() {
        if (!view.offlinePractice) return
        val message = when {
            usb.isNotEmpty() || wifi.any { it.compatible && link.savedPc(it.identity) != null } -> "Choose a connection to your computer."
            checkingDiscovery -> "Looking for nearby computers…"
            else -> "No saved computers discovered. Try Refresh, a saved address or a pairing QR."
        }
        if (discoveryStatus.text != message) discoveryStatus.text = message
    }
    init {
        setBackgroundColor(0x99000000.toInt()); isClickable=true
        header.addView(back)
        header.addView(heading,LinearLayout.LayoutParams(0,-2,1f))
        val close = HubV2Style.icon(context, "close", "Close connection hub") { dismiss() }
        shell.assemble(header, close)
        shell.content.addView(mainArea,FrameLayout.LayoutParams(-1,-1))
        primary.addView(list,LinearLayout.LayoutParams(-1,-2))
        footer.addView(pairAction,LinearLayout.LayoutParams(-1,-2))
        footer.addView(refreshAction,LinearLayout.LayoutParams(-1,-2).apply{topMargin=dp(HubV2Style.RAIL_GAP)})
        footer.addView(discoveryStatus,LinearLayout.LayoutParams(-1,-2).apply{topMargin=dp(HubV2Style.RAIL_GAP)})
        shell.content.addView(page,FrameLayout.LayoutParams(-1,-1));page.visibility=GONE
        primary.addView(progress,LinearLayout.LayoutParams(-1,-2).apply{topMargin=dp(HubV2Style.GAP)})
        failureActions.addView(HubV2Style.button(context,"Retry connection"){selected?.let{pick(it)}},LinearLayout.LayoutParams(0,-2,1f))
        failureActions.addView(HubV2Style.button(context,"View details"){
            val id=selected
            if(id!=null && link.savedPc(id.identity)!=null) details(id.identity) else help()
        },LinearLayout.LayoutParams(0,-2,1f))
        primary.addView(failureActions,LinearLayout.LayoutParams(-1,-2))
        discoveryStatus.setOnClickListener{help()}
        addView(shell,LayoutParams(-1,-2,Gravity.BOTTOM or Gravity.CENTER_HORIZONTAL).apply{bottomMargin=dp(4)})
        background(management=false){
            val prefs=context.applicationContext.getSharedPreferences("hub-pc-labels",Context.MODE_PRIVATE)
            val cached=link.trustedPins.mapNotNull { id->prefs.getString(id,null)?.let{id to it} }.toMap()
            val local=link.trustedPins.mapNotNull { id->prefs.getString("nickname-"+id,null)?.let{id to it} }.toMap()
            post{if(open){aliases=local;rendered=null;render()}}
            cached
        }
        empty.setPadding(0,dp(HubV2Style.GAP),0,dp(HubV2Style.GAP));list.addView(empty)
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
    override fun onAttachedToWindow() { super.onAttachedToWindow(); browse() }
    override fun onDetachedFromWindow() { shutdown(); super.onDetachedFromWindow() }
    override fun onVisibilityAggregated(isVisible: Boolean) {
        super.onVisibilityAggregated(isVisible)
        browse()
    }

    private fun browse() {
        val visible = open && isAttachedToWindow && isShown && windowVisibility == VISIBLE &&
            view.offlinePractice && !pairing && actionPages.isEmpty() && !busy
        if (visible == browsing) return
        browsing = visible
        if (visible) {
            wifi = emptyList()
            usb = emptyList()
            discovery.value.start()
            wired.value.start()
        } else {
            discovery.value.stop()
            wired.value.stop()
            checkingDiscovery = false
        }
    }

    fun update(next: LinkView) {
        view = next
        if (next.connected) {
            val pin = link.connectedPcPin?.lowercase()
            if (pin != null && (selected?.identity != pin || selected?.transport != link.transport))
                selected = ConnectionRowKey(pin, link.transport)
        }
        val message=localError?:if(next.stage==LinkStage.FAILED)next.reason else if(next.connected) "Controls stay neutral while this hub is open." else if(!next.offlinePractice)next.reason else ""
        if(progress.text!=message)progress.text=message
        progress.visibility=if(message.isEmpty()||pairing||actionPages.isNotEmpty())GONE else VISIBLE
        failureActions.visibility=if(!pairing && actionPages.isEmpty() && next.stage==LinkStage.FAILED)VISIBLE else GONE
        failureActions.getChildAt(0).visibility=if(next.stage == LinkStage.FAILED &&
            SheetContentPolicy.canRetry(next,selected?.identity,link.trustedPins))VISIBLE else GONE
        if (!next.offlinePractice) discoveryStatus.text =
            if (next.connected) "Connected via ${link.transport.label}" else "Connecting via ${link.transport.label}…"
        browse()
        updateDiscoveryStatus()
        render()
    }
    private fun render() {
        if (!open) return
        val savedComputers = link.trustedComputers
        if (rendered?.matches(savedComputers, wifi, usb, selected, view.stage, view.connected, busy) == true) return
        rendered = RenderInputs(savedComputers, wifi, usb, selected, view.stage, view.connected, busy)
        val saved = link.savedPcEndpoints
        val trusted = link.trustedPins
        val evidence = found
        val model = HubDirectory.computers(saved, evidence)
        val advertised = evidence.filter { it.compatible }.map { it.key }.toSet()
        val authenticated = if (view.connected) selected else null
        val ids = model.map { it.key }.toSet()
        rows.keys.filter { it !in ids }.toList().forEach { id -> list.removeView(rows.remove(id)?.box) }
        empty.visibility = if (saved.isEmpty()) VISIBLE else GONE
        val emptyCopy=SheetContentPolicy.emptyText(view)
        if(empty.text!=emptyCopy)empty.text=emptyCopy
        val buildId = model.firstOrNull { it.key !in rows }?.key
        var deferred = false
        model.forEachIndexed { index, pc ->
            if (pc.key !in rows && pc.key != buildId) { deferred = true; return@forEachIndexed }
            val row = rows.getOrPut(pc.key) {
                val target = dp(HubV2Style.TOUCH_TARGET)
                val verticalInset = dp(HubV2Style.ROW_INSET)
                val box = LinearLayout(context).apply {
                    gravity = Gravity.CENTER_VERTICAL
                    setPadding(dp(8),verticalInset,dp(4),verticalInset)
                }
                val pick = HubV2Style.button(context, ""){this@ConnectionHub.pick(pc.key)}.apply {
                    gravity=Gravity.START or Gravity.CENTER_VERTICAL
                    setPadding(paddingLeft,verticalInset,paddingRight,verticalInset)
                    val glyph=HubV2Style.Glyph(context,"pc").apply{setBounds(0,0,dp(29),dp(29))}
                    setCompoundDrawablesRelative(glyph,null,null,null);compoundDrawablePadding=dp(16)
                }
                val menu = HubV2Style.icon(context,"more","Computer actions"){menu(pc.key)}
                box.addView(pick, LinearLayout.LayoutParams(0, -2, 1f))
                val pill = HubV2Style.label(context, pc.transport.label, 12f, 600).apply {
                    background = HubV2Style.shape(context, HubV2Style.menu, 12, true)
                    setPadding(dp(9), dp(5), dp(9), dp(5))
                    importantForAccessibility = IMPORTANT_FOR_ACCESSIBILITY_NO
                }
                val chevron = HubV2Style.icon(context,"chevron","Connect via ${pc.transport.label}"){this@ConnectionHub.pick(pc.key)}
                box.addView(pill, LinearLayout.LayoutParams(-2, -2))
                box.addView(chevron,LinearLayout.LayoutParams(target,target))
                box.addView(menu, LinearLayout.LayoutParams(target,target))
                box.setOnClickListener{pick(pc.key)}
                list.addView(box, minOf(index + 1, list.childCount), LinearLayout.LayoutParams(-1, -2).apply { bottomMargin = dp(HubV2Style.GAP) })
                Row(box, pick, chevron, menu)
            }
            val name = aliases[pc.identity] ?: names[pc.identity] ?: wifi.firstOrNull { it.identity == pc.identity }?.name ?:
                "My computer ${trusted.indexOf(pc.identity) + 1}"
            val status = HubDirectory.status(view, selected == pc.key, authenticated == pc.key,
                pc.key in advertised, false, pc.compatible)
            val detail = when (status) {
                HubDirectory.Status.UNKNOWN -> "Saved · not verified"
                HubDirectory.Status.CHECKING -> "Connecting…"
                HubDirectory.Status.AVAILABLE -> if (pc.transport == ConnectionTransport.USB) "Available" else "Discovered"
                else -> status.label
            }
            val label = context.getString(R.string.hub_computer_row, name, "• $detail")
            if (row.connect.text.toString() != label) row.connect.text = android.text.SpannableString(label).apply {
                setSpan(android.text.style.AbsoluteSizeSpan(android.util.TypedValue.applyDimension(android.util.TypedValue.COMPLEX_UNIT_SP,17f,resources.displayMetrics).toInt()), 0, name.length, 0)
                if(android.os.Build.VERSION.SDK_INT>=28){
                    setSpan(android.text.style.TypefaceSpan(HubV2Style.type(600)),0,name.length,0)
                    setSpan(android.text.style.TypefaceSpan(HubV2Style.type(400)),name.length,label.length,0)
                }
                setSpan(android.text.style.RelativeSizeSpan(.94f),name.length,label.length,0)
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
            row.connect.isEnabled = pc.identity in trusted && HubDirectory.canConnect(view, busy, pc.compatible)
            row.menu.visibility = if (pc.identity in trusted) VISIBLE else GONE
            row.menu.isEnabled = !busy
            val description = "$name, ${pc.transport.label}, $detail"
            if (row.connect.contentDescription != description) row.connect.contentDescription = description
            row.chevron.isEnabled=row.connect.isEnabled
            val active=selected==pc.key && (!view.offlinePractice || view.stage==LinkStage.FAILED)
            row.box.background=if(active)android.graphics.drawable.LayerDrawable(arrayOf(
                HubV2Style.rowBackground(context,true),HubV2Style.shape(context,HubV2Style.accent,2))).apply{
                    setLayerSize(1,dp(3),dp(28));setLayerGravity(1,Gravity.START or Gravity.CENTER_VERTICAL)
                }else HubV2Style.rowBackground(context)
        }
        if (deferred && !buildPending) { buildPending = true; postOnAnimation(buildMore) }
        refreshAction.isEnabled=view.offlinePractice && !busy
        pairAction.isEnabled=view.offlinePractice && !busy
    }

    private fun pick(key: ConnectionRowKey) {
        if (!HubDirectory.canConnect(view, busy, true)) return
        val pc = HubDirectory.computers(link.savedPcEndpoints, found).firstOrNull { it.key == key }
            ?: link.savedPcEndpoints.firstOrNull { it.key == key } ?: return
        connectRow(pc)
    }

    private fun connectRow(pc: DiscoveredPc) {
        if (!HubDirectory.canConnect(view, busy, pc.compatible)) return
        selected = pc.key
        localError=null
        try { connect(pc); update(link.view) } catch (_: Exception) { progress.text = context.getString(R.string.hub_retry_error) }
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
        pairActions?.visibility=if(action==null&&pairing)VISIBLE else GONE
        back.visibility=if(pairing||action!=null)VISIBLE else GONE
        heading.text=action?.title?:context.getString(if(pairing)R.string.hub_v2_pair else R.string.hub_v2_computers)
        update(link.view)
    }
    private fun menu(key: ConnectionRowKey){
        val anchor=rows[key]?.menu?:return
        val id = key.identity
        closeMenu()
        val shade=FrameLayout(context).apply{isClickable=true;setOnClickListener{closeOverlay()}}
        val box=LinearLayout(context).apply{orientation=VERTICAL;background=HubV2Style.shape(context,HubV2Style.menu,12,true);setPadding(dp(8),dp(8),dp(8),dp(8));isClickable=true}
        box.addView(HubV2Style.label(context,aliases[id]?:names[id]?:"Saved computer",13f,600))
        listOf("Retry connection","Change saved Wi-Fi address","Connection details","Rename display name","Forget this PC").forEachIndexed{i,label->
            box.addView(HubV2Style.button(context,label){closeOverlay();when(i){0->pick(key);1->editAddress(id);2->details(id);3->rename(id);4->confirmForget(id)}}.apply{
                gravity=Gravity.START or Gravity.CENTER_VERTICAL;isEnabled=i==2 || (view.offlinePractice && !busy)
                val glyph=HubV2Style.Glyph(context,listOf("refresh","edit","info","pc","trash")[i]).apply{setBounds(0,0,dp(18),dp(18))}
                setCompoundDrawablesRelative(glyph,null,null,null);compoundDrawablePadding=dp(10)
                if(i==4)setTextColor(HubV2Style.danger)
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
        val addresses = ConnectionTransport.entries.joinToString("\n") { transport ->
            val row = found.firstOrNull { it.identity == id && it.transport == transport && it.compatible }
            val endpoint = if (row != null) PcEndpoint(row.host, row.port) else pc.endpoint(transport)
            "${transport.label} address: ${endpoint ?: "No saved address"}"
        }
        val box=modal("Connection details","$addresses\nTLS identity: ${pc.pin}\n\nThe saved TLS pin is checked on every connection.")
        if (!view.offlinePractice) {
            box.addView(HubV2Style.button(context,"Disconnect / cancel connection"){action(ConnectionMenuAction.DISCONNECT);closeOverlay()})
        } else {
            link.savedPcEndpoints.filter { it.identity == id }.forEach { saved ->
                box.addView(HubV2Style.button(context,"Try saved ${saved.transport.label} address") {
                    closeOverlay()
                    connectRow(saved)
                })
            }
        }
        box.addView(HubV2Style.button(context,"Troubleshooting report"){help()})
    }
    private fun help(){val report=link.connectionReport();val box=modal("Connection report",report)
        box.addView(HubV2Style.button(context,"Copy report"){
            (context.getSystemService(Context.CLIPBOARD_SERVICE) as android.content.ClipboardManager).setPrimaryClip(android.content.ClipData.newPlainText("DriveBench",report))
        })
        if(!view.offlinePractice)box.addView(HubV2Style.button(context,"Disconnect / cancel connection"){action(ConnectionMenuAction.DISCONNECT);closeOverlay()})
    }
    private fun editAddress(id:String){
        val saved=link.savedPc(id)?:return
        val field=EditText(context).apply{setText(saved.wifiEndpoint?.host.orEmpty());setTextColor(HubV2Style.text);setSingleLine();inputType=android.text.InputType.TYPE_CLASS_PHONE}
        val box=modal("Change saved Wi-Fi address","PC identity and credential remain unchanged.");box.addView(field)
        box.addView(HubV2Style.button(context,"Save address",true){
            try{val address=SavedPairing.wifiAddress(saved,field.text.toString()).host;closeOverlay();background{link.changeSavedAddress(id,address);emptyMap()}}
            catch(_:IllegalArgumentException){field.error="Enter a local IPv4 address"}
        })
    }
    private fun rename(id:String){
        val field=EditText(context).apply{setText(aliases[id]?:names[id].orEmpty());setTextColor(HubV2Style.text);setSingleLine();filters=arrayOf(android.text.InputFilter.LengthFilter(48))}
        val box=modal("Rename display name","Local nickname only. Authentication identity stays unchanged.");box.addView(field)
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
        val box=modal("Forget this computer?","Remove this computer’s credential and saved USB and Wi-Fi addresses from this phone. Connecting again requires a pairing QR.")
        box.addView(HubV2Style.button(context,"Cancel"){closeOverlay()})
        box.addView(HubV2Style.button(context,"Forget PC"){
            closeOverlay();background{link.forgetPc(id);context.applicationContext.getSharedPreferences("hub-pc-labels",Context.MODE_PRIVATE).edit{remove(id);remove("nickname-"+id)};emptyMap()}
        }.apply{setTextColor(HubV2Style.danger)})
    }
    private fun showPairing(){
        if(!view.offlinePractice||busy)return
        closeMenu();pairing=true
        if(pairBody==null){
            val body=HubPairingSteps(context)
            body.addView(HubV2Style.pairingStep(context,"1 — On your PC","Open DriveBench Receiver and choose New pairing QR.","pc"))
            body.addView(HubV2Style.pairingStep(context,"2 — On your phone","Scan the QR displayed by the Receiver.","scanner"))
            val actions=HubPairingActions(context,
                HubV2Style.action(context,"Paste pairing code instead","clipboard"){pasteCode()},
                HubV2Style.action(context,"Scan QR code","qr",true){action(ConnectionMenuAction.SCAN)})
            pairBody=body;pairActions=actions
            page.addView(HubPairingWorkspace(context,body,actions),FrameLayout.LayoutParams(-1,-1))
        }
        syncPage()
    }
    private fun refreshDiscovery() {
        if (!view.offlinePractice || busy || !browsing) return
        discovery.value.stop()
        discovery.value.start()
        wired.value.refresh()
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
        if(pairing){pairing=false;rendered=null;syncPage()}else dismiss()
    }

    private fun background(management: Boolean = true, work: () -> Map<String, String>) {
        if (management) { busy = true; localError=null; update(link.view) }
        AsyncTask.THREAD_POOL_EXECUTOR.execute {
            val result = runCatching(work)
            post {
                if (!open) return@post
                if (management) busy = false
                result.onSuccess { names = names + it }.onFailure { localError = context.getString(R.string.hub_storage_error) }
                rendered = null
                update(link.view)
            }
        }
    }
    private fun shutdown() {
        if (discovery.isInitialized()) {
            discovery.value.stop()
        }
        if (wired.isInitialized()) wired.value.stop()
        browsing = false
        removeCallbacks(buildMore)
        buildPending = false
        closeMenu()
        actionPages.forEach { shell.content.removeView(it.scroll) }
        actionPages.clear()
    }
    fun dismiss() { if (open) { open = false; shutdown(); onDismiss?.invoke() } }
}
