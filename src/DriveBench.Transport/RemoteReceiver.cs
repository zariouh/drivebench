using System.Buffers.Binary;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;

using DriveBench.Core;

namespace DriveBench.Transport;

public readonly record struct ReceiverView(string Message, bool Connected, bool Armed, bool Sync, uint Epoch,
    double UncertaintyMs, ulong ReceivedSequence, ulong AppliedSequence, bool Recovering = false)
{
    public long PairingExpiresUs { get; init; }
    public ulong AcceptedSequence { get; init; }
    public string? PhoneName { get; init; }
    public bool Authenticating { get; init; }
    public bool Resuming { get; init; }
    public bool WaitingForNeutralProof { get; init; }
    public bool ControlsInterrupted { get; init; }
    public bool PreviousPhoneEnded { get; init; }
    public bool DisconnectedOnPc { get; init; }
    public bool PairingAttemptFailed { get; init; }
}



/// <summary>One phone, ephemeral trust, pinned TLS control, authenticated full-state UDP.</summary>
public sealed class RemoteReceiver : IAsyncDisposable
{
    public static string Version { get; } = System.Reflection.Assembly.GetEntryAssembly()?.GetName() is
        { Name: "DriveBench.Receiver", Version: { } version } ? version.ToString(3) :
        typeof(RemoteReceiver).Assembly.GetName().Version!.ToString(3);
    private static int RejectionCode(string reason) => reason switch
    {
        "None" => 0, "Session" => 1, "Sequence" => 2, "Stop" => 3, "Epoch" => 4,
        "Suspended" => 5, "PhoneAge" => 6, "Released" => 7, "NotNeutral" => 8,
        "RecoverySource" => 9, "HostNeutral" => 10, "NotArmedOrMode" => 11,
        "PacketAge" => 12, "Clock" => 13, "SourceAge" => 14, "Future" => 15,
        "BeforeOutputReplacement" => 16, _ => 255
    };
    internal static readonly LatencyTrace Latency = new("receiver");
#if DB11
    public static void FinalizeDiagnostics() => Latency.SaveCompact();
    public static void InitializeDiagnostics() => Latency.RecordWorker("wpf");
    public static bool FrozenPreview => Latency.Experiment?.Window?.FrozenPreview == true;
    public static InterruptionWindow.Scope Measure(string role) => Latency.Experiment?.Window?.Measure(role) ?? default;
#endif
    private sealed class Session(CancellationToken token, IPAddress address)
    {
        public readonly CancellationTokenSource Stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        public readonly Admission Input = new();
        public readonly InputDiagnostics Diagnostics = new();
        public readonly SemaphoreSlim Changed = new(0,1);
        public bool Retired;
        public ulong Id = BinaryPrimitives.ReadUInt64LittleEndian(RandomNumberGenerator.GetBytes(8)) & 0x7fff_ffff_ffff_ffff;
        public readonly byte[] InKey = RandomNumberGenerator.GetBytes(32), OutKey = RandomNumberGenerator.GetBytes(32);
        public readonly IPAddress Address = address;
        public readonly DatagramSource PeerAddress = DatagramSource.ForAddress(address);
        public string? PhoneName;
        public bool WelcomeSent;
        public bool Resuming;
        public bool DisconnectedOnPc;
        public (ushort Port, SocketAddress Address)? Endpoint;
        public void PinEndpoint(ushort port) =>
            Endpoint ??= (port, new IPEndPoint(Address, port).Serialize());
        public int Samples;
        public long LastCommand;
        public bool ButtonProtocol;
        public DigitalAdmission? Digital;
        public bool AutomaticControls;
        public bool OutputReleasePending;
        public bool PostureProtocol;
        public bool DisconnectRequested;
        public bool ClosingOnPc;
        public readonly TaskCompletionSource ControlEnded = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly RemoteGameButton GameButton = new();
        public FeedbackCadence FeedbackCadence;
        public uint FeedbackGeneration;
        public ulong StatusSequence;
        public ulong AcceptedSequence;
    }
    private readonly SemaphoreSlim _feedbackWake = new(0, 1);
    private readonly bool _dedicatedFeedback = WindowsExecutionProfile.DedicatedFeedback;

    private void WakeFeedback()
    {
        if (_feedbackWake.CurrentCount == 0)
            try { _feedbackWake.Release(); } catch (SemaphoreFullException) { }
    }

    private void RecordScheduler(int category, ulong session, ulong sequence = 0, long a = 0, long b = 0,
        long c = 0, long d = 0, long e = -1, long f = -1)
    {
        if (Latency.Compact) Latency.Add(new(LatencyTrace.Stage.FeedbackScheduler, session, sequence,
            null, a, b, c, d, e, f, Flags: category));
    }

    internal int FeedbackThreadId { get; private set; }
    private readonly object _gate;
    private readonly IOutputOwner _output;
    private readonly CancellationTokenSource _stop = new();
    private readonly SemaphoreSlim _slots = new(2);
    private X509Certificate2 _certificate;
    private readonly Dictionary<X509Certificate2, int> _certificateUsers = new(ReferenceEqualityComparer.Instance);
    private readonly TrustedDeviceStore? _trust;
    private readonly bool _borrowedTrust;
    internal bool HasActivePhone => _active != null; // Called under the shared session gate.
    internal void InvalidateInvitation()
    {
        _credential = _bootstrap = null;
        _pairUntil = 0;
    }

    internal RemoteReceiver(IOutputOwner output, TrustedDeviceStore trust, AdmissionTrace? trace, bool borrowTrust)
        : this(output, null, trust, trace)
    {
        _borrowedTrust = borrowTrust;
    }
    private readonly AdmissionTrace? _admissionTrace;
    private readonly Func<CancellationToken, Task>? _beforeFeedbackSend;
    private readonly List<Task> _clients = [];
    private TcpListener? _listener;
    private UsbReceiverBinding? _usb;
    private volatile bool _usbLost;
    public bool UsbLost => _usbLost;
    public string TransportReport => _usb is { } usb
        ? $"Transport: USB tethering; adapter={usb.AdapterName}; index={usb.Index}; local={usb.Address}/{usb.PrefixLength}; " +
          $"binding={(usb.Address.IsIPv6LinkLocal ? "IPv6 link-local scope" : "Winsock interface list")}; link={(_usbLost ? "lost" : "selected")}"
        : "Transport: Wi-Fi / LAN";
    private Socket? _udp;
    private Task[] _tasks = [];
    private Task? _shutdown;
    private ReceiveWorker? _ingress;
    private readonly Queue<string> _receiveFaults = new();
    private long _faultNumber, _retiredSuspensions, _retiredRecoveries;
    internal string? LastHandshakeFailure { get; private set; }
    internal bool ControlClientsDrained => _slots.CurrentCount == 2;
    public long ReceiveFaultNumber => Interlocked.Read(ref _faultNumber);
    public void SaveCompactTiming()
    {
        if (!Latency.Compact) return;
        if (_ingress is { } ingress)
            Latency.Add(new(LatencyTrace.Stage.IngressTotals, 0, 0, null, ingress.Received, ingress.Overflow, ingress.Invalid,
                _retiredSuspensions, _retiredRecoveries));
        Latency.SaveCompact(TransportReport);
    }

#if DRIVEBENCH_SOAK_WINDOWS
    // Sampled by the engineering workload at interval boundaries only.
    internal (long Read, long Overflow, long Invalid, long Suspended, long Recovered) SoakCounters()
    {
        lock (_gate)
            return (_ingress?.Received ?? 0, _ingress?.Overflow ?? 0, _ingress?.Invalid ?? 0,
                _retiredSuspensions + (_active?.Input.SuspensionCount ?? 0),
                _retiredRecoveries + (_active?.Input.RecoveryCount ?? 0));
    }
#endif

    public string ReceiveTimingReport
    {
        get { lock (_gate) return $"DriveBench Receiver{Version} receive timing — worker checkpoint, 150 ms watchdog\nLocal processing measurements, not radio-only. Times in microseconds. Maxima cover this receiver lifetime.\n" +
            TransportReport + "\n" + (_ingress?.Report() ?? "not started") +
            $"\nCurrent session input sequence: accepted={_active?.AcceptedSequence ?? 0}, last submitted movement={_output.AppliedNetworkSequence}. Zero means no sequence recorded.\n" +
            $"Recovery lifetime: suspensions={_retiredSuspensions+(_active?.Input.SuspensionCount ?? 0)}, completed={_retiredRecoveries+(_active?.Input.RecoveryCount ?? 0)}; active-recovering={_active?.Input.Recovering ?? false}; window-us={Admission.RecoveryWindowUs}, policy={Admission.RecoveryPolicy}, source-hold-us={InputTiming.SourceHoldUs}\nGC collection counts: {GC.CollectionCount(0)}/{GC.CollectionCount(1)}/{GC.CollectionCount(2)} (counts do not identify a pause cause)\n" + string.Join("\n",_receiveFaults); }
    }
    // Under _gate. Keep the evidence from the original epoch without invoking formatters.
    private readonly record struct ReceiveEvidence(DateTimeOffset Utc, long Now, ulong Id, uint Epoch,
        bool Armed, bool Recovering, long Remaining, int Completed, string? Rejection, ReceiveWorker.Evidence? Worker);

    private ReceiveEvidence CaptureReceive()
    {
        long now = MonoClock.Us;
        var input = _active?.Input;
        return new(DateTimeOffset.UtcNow, now, _active?.Id ?? 0, input?.Epoch ?? 0,
            input?.Armed ?? false, input?.Recovering ?? false, Math.Max(0,(input?.RecoveryUntilUs ?? 0)-now),
            input?.RecoveryCount ?? 0, input?.LastRejection, _ingress?.Capture(now));
    }

    private void FreezeReceive(string reason) => FreezeReceive(reason, CaptureReceive());

    private void FreezeReceive(string reason, in ReceiveEvidence e)
    {
        string line;
        try
        {
            string state = e.Id != 0 ? $"session={e.Id} net-epoch={e.Epoch} armed={e.Armed} recovering={e.Recovering} recovery-left-us={e.Remaining} completed={e.Completed} drop={e.Rejection}; " : "no active session; ";
            line = $"{e.Utc:O} pc-us={e.Now} reason={reason}; " + state + (e.Worker?.Format() ?? "not started");
        }
        catch (FormatException)
        {
            line = FormattableString.Invariant($"{e.Utc:O} pc-us={e.Now} reason={reason}; session={e.Id} net-epoch={e.Epoch} armed={e.Armed}; timing unavailable");
        }
        if (_receiveFaults.Count >= 64) _receiveFaults.Dequeue();
        _receiveFaults.Enqueue(line);
        Interlocked.Increment(ref _faultNumber);
    }
    private void Retire(Session s)
    {
        if(s.Retired) return;
        int invalidated = s.FeedbackCadence.Invalidate(0, false);
        for (int i = 0; i < invalidated; i++) RecordScheduler(4, s.Id);
        s.Retired=true;_retiredSuspensions+=s.Input.SuspensionCount;_retiredRecoveries+=s.Input.RecoveryCount;
    }
    // One sequential TLS pump owns these wire objects. Each write completes
    // before the next mutation. Property names and order match the existing JSON.
    private sealed class Tick
    {
        public string type => "tick";
        public long pc1 { get; set; }
    }

    private sealed class Acknowledgement
    {
        public string type => "ack";
        public uint epoch { get; set; }
        public bool armed { get; set; }
        public bool recovering { get; set; }
        public int recoveries { get; set; }
        public bool postureSuspended { get; set; }
        public bool sync { get; set; }
        public bool ready { get; set; }
        public bool real { get; set; }
        public long command { get; set; }
        public bool terminal { get; set; }
        public string? closeCause { get; set; }
        public string reason { get; set; } = "";
    }

    private static void Notify(Session s)
    {
        // A coalesced state-change notification, never a periodic input/lease renewal.
        if (s.Changed.CurrentCount == 0)
            try { s.Changed.Release(); } catch (SemaphoreFullException) { }
    }
    private Session? _active;
    private string? _bootstrap, _credential;
    private long _pairUntil;
    private long _failedPairingInvitation;
    private bool _previousPhoneEnded, _disconnectedOnPc;
    private string? _message;
    public const int DefaultControlPort = 49174, DefaultInputPort = 49173;
    private bool _controlListenerFailed;
    public IPEndPoint? ListeningEndpoint
    {
        get
        {
            lock (_gate)
                return _shutdown == null && !_stop.IsCancellationRequested && !_usbLost && !_controlListenerFailed
                    ? _listener?.LocalEndpoint as IPEndPoint : null;
        }
    }
    public int ControlPort => (_listener?.LocalEndpoint as IPEndPoint)?.Port ?? 0;
    public int InputPort => (_udp?.LocalEndPoint as IPEndPoint)?.Port ?? 0;
    public string Fingerprint { get; }

    private static string Pin(X509Certificate2 certificate) =>
        Convert.ToHexString(certificate.GetCertHash(HashAlgorithmName.SHA256)).ToLowerInvariant();

    // Called under the session gate on TLS admission only. No timer, active
    // session mutation, disk write or change to discovery and enrollment IDs.
    internal void MaintainCertificate(DateTimeOffset now)
    {
        lock (_gate)
        {
            if (_trust == null || _active != null || _certificate.NotAfter.ToUniversalTime() > now.UtcDateTime.AddHours(1)) return;
            var previous = _certificate;
            _certificate = _trust.IssueLeaf(now);
            if (!_certificateUsers.ContainsKey(previous)) previous.Dispose();
        }
    }

    // Listener construction runs off the dispatcher, before binding or taking the trust gate.
    // Prepare the Transport entry point once without invoking it or retaining a listener.
    private static readonly Lazy<bool> DatagramHandlerPrepared = new(() =>
    {
        var handler = typeof(RemoteReceiver).GetMethod(nameof(ProcessDatagram),
            BindingFlags.Instance | BindingFlags.NonPublic, [typeof(byte[]), typeof(DatagramSource), typeof(long)])
            ?? throw new MissingMethodException(nameof(RemoteReceiver), nameof(ProcessDatagram));
        try
        {
            RuntimeHelpers.PrepareMethod(handler.MethodHandle);
#if DB11_IMMEDIATE
            // Compile dependencies before bind. Never run a synthetic packet through admission.
            foreach (var method in new[]
            {
                // Both minimized DB-11 runs first compiled these on the WPF thread at restore.
                typeof(HostConnection).GetMethod(nameof(HostConnection.ReadPreviewStatus)),
                typeof(ReceiverView).GetProperty(nameof(ReceiverView.PhoneName))?.GetMethod,
                typeof(RemoteReceiver).GetProperty(nameof(FrozenPreview))?.GetMethod,
                typeof(InputPacket).GetMethod(nameof(InputPacket.TryDecode)),
                typeof(Wire).GetMethod(nameof(Wire.Authentic)),
                typeof(Admission).GetMethod(nameof(Admission.Accept)),
                typeof(DigitalAdmission).GetMethod(nameof(DigitalAdmission.Observe), BindingFlags.Instance | BindingFlags.NonPublic),
                typeof(DigitalPacket).GetMethod(nameof(DigitalPacket.Valid), BindingFlags.Instance | BindingFlags.NonPublic),
                typeof(DigitalFrame).GetMethod(nameof(DigitalFrame.Reset)),
                typeof(PendingDigital).GetMethod(nameof(PendingDigital.Merge))
            })
                if (method != null) RuntimeHelpers.PrepareMethod(method.MethodHandle);
#endif
            return true;
        }
        catch (NotSupportedException)
        {
            return false; // Runtime lacks explicit preparation. Keep normal first-use execution.
        }
    });

    public RemoteReceiver(IOutputOwner output) : this(output, null, null, null) { }
    public RemoteReceiver(IOutputOwner output, TrustedDeviceStore trust) : this(output, null, trust, null) { }
    public RemoteReceiver(IOutputOwner output, TrustedDeviceStore trust, AdmissionTrace? admissionTrace)
        : this(output, null, trust, admissionTrace) { }
    internal RemoteReceiver(IOutputOwner output, Func<CancellationToken, Task>? beforeFeedbackSend,
        AdmissionTrace? admissionTrace = null)
        : this(output, beforeFeedbackSend, null, admissionTrace) { }
    private RemoteReceiver(IOutputOwner output, Func<CancellationToken, Task>? beforeFeedbackSend,
        TrustedDeviceStore? trust, AdmissionTrace? admissionTrace)
    {
        _ = DatagramHandlerPrepared.Value;
        _output = output; _beforeFeedbackSend=beforeFeedbackSend; _trust = trust;
        _admissionTrace = admissionTrace;
        _gate = trust?.Gate ?? new object();
        if (trust != null) { _certificate = trust.Attach(this); Fingerprint = Pin(_certificate); return; }
        // Windows Schannel needs an OS-backed temporary user key; an EphemeralKeySet import cannot serve TLS there.
        byte[] pfx = TrustedDeviceStore.NewCertificate(DateTimeOffset.UtcNow);
        try { _certificate = X509CertificateLoader.LoadPkcs12(pfx, null,
            OperatingSystem.IsWindows() ? X509KeyStorageFlags.UserKeySet : X509KeyStorageFlags.EphemeralKeySet); }
        finally { CryptographicOperations.ZeroMemory(pfx); }
        Fingerprint = Pin(_certificate);
    }
    public TrustedDeviceStore.Phone[] TrustedPhones
    { get { lock (_gate) return _trust?.Phones ?? []; } }
    private string? _lastAuthenticatedPhone;
    public string? LastAuthenticatedPhone
    {
        get { lock (_gate) return _lastAuthenticatedPhone; }
    }

    public bool RenameTrustedPhone(string id, string? nickname)
    {
        lock (_gate)
            return _active == null && !_stop.IsCancellationRequested && _trust?.Rename(id, nickname) == true;
    }

    public bool RevokeSelectedTrustedPhones(string keptId, IReadOnlyCollection<string> ids)
    {
        lock (_gate)
            return _active == null && !_stop.IsCancellationRequested && _lastAuthenticatedPhone == keptId &&
                _trust?.RevokeSelected(keptId, ids) == true;
    }

    public bool RevokeTrustedPhone(string id)
    {
        lock (_gate)
        {
            // Persist while disconnected only; never put trust disk I/O on a driving session.
            if (_active != null || _stop.IsCancellationRequested) return false;
            return _trust?.Revoke(id) ?? false;
        }
    }
    public bool ForgetTrustedPhones()
    {
        lock (_gate)
        {
            if (_active != null || _stop.IsCancellationRequested) return false;
            _trust?.ForgetAll();
            _credential = _bootstrap = null;
            _pairUntil = 0;
            _message = "Trusted phones forgotten. Create a new pairing QR.";
            return true;
        }
    }
    private (uint Subnet, uint Mask)? _lanSubnet;

    public void Start(IPAddress address, int controlPort = DefaultControlPort, int inputPort = DefaultInputPort,
        UsbReceiverBinding? usb = null, int? lanPrefixLength = null)
    {
        lock (_gate)
        {
            if (_shutdown != null) throw new ObjectDisposedException(nameof(RemoteReceiver));
            if (_listener != null) throw new InvalidOperationException("Receiver already started");
            if (lanPrefixLength is { } prefix)
            {
                if (usb != null || address.AddressFamily != AddressFamily.InterNetwork || prefix is < 1 or > 32)
                    throw new ArgumentException("LAN requires an IPv4 address and its local prefix.");
                uint mask = uint.MaxValue << (32 - prefix);
                _lanSubnet = (Ipv4Number(address) & mask, mask);
            }
            else _lanSubnet = null;
            var listener = new TcpListener(address, controlPort);
            var udp = new Socket(address.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
            try
            {
                if (usb != null)
                {
                    if (!usb.Address.Equals(address) || usb.Index <= 0 || !usb.IsAvailable())
                        throw new IOException("The selected USB adapter is unavailable. Enable tethering and refresh the adapter list.");
                    usb.Configure(listener.Server);
                    usb.Configure(udp);
                }
                listener.Start(2);
                udp.ReceiveBufferSize = 16_384;
                udp.Bind(new IPEndPoint(address, inputPort));
                if (_dedicatedFeedback && !OperatingSystem.IsWindows()) udp.SendTimeout = 50;
                _usb = usb;
                _listener = listener;
                _udp = udp;
#if DB11
                if (Latency.Experiment?.Window is { } window) window.Port = InputPort;
#endif
                _ingress = new ReceiveWorker(udp, ProcessDatagram,
                    ReceiveFailed, _admissionTrace, Latency);
                _ingress.Start();
                Task feedback = _dedicatedFeedback
                    ? Task.Factory.StartNew(FeedbackLoop, CancellationToken.None, TaskCreationOptions.LongRunning,
                        TaskScheduler.Default).Unwrap()
                    : Task.Run(FeedbackLoop);
                int boundControlPort = ((IPEndPoint)listener.LocalEndpoint).Port;
                _tasks = usb == null
                    ? [Task.Run(AcceptLoop), feedback, Task.Run(WatchLoop)]
                    : [Task.Run(AcceptLoop), feedback, Task.Run(WatchLoop), Task.Run(() => WatchUsb(usb)),
                        _trust == null ? Task.CompletedTask : Task.Run(() => UsbEndpointDiscovery.Listen(usb, boundControlPort,
                            SignUsbEndpoint, error => RecordConnectionEvent("usb-discovery", error), _stop.Token))];
            }
            catch
            {
                listener.Stop();
                _ingress?.Stop();
                udp.Dispose();
                // A partial worker start is drained by disposal before it can use another socket.
                if (_ingress == null) { _listener = null; _udp = null; }
                throw;
            }
        }
    }
    private readonly Queue<string> _connectionEvents = new();
    public string ConnectionEvents
    {
        get { lock (_gate) return string.Join('\n', _connectionEvents); }
    }
    private void RecordConnectionEvent(string stage, Exception error)
    {
        lock (_gate)
        {
            if (_connectionEvents.Count == 12) _connectionEvents.Dequeue();
            _connectionEvents.Enqueue($"{DateTimeOffset.UtcNow:O} monotonic-us={MonoClock.Us} stage={stage} " +
                $"error={error.GetType().Name} hresult=0x{error.HResult:X8}" +
                (error is SocketException socket ? $" socket={socket.SocketErrorCode}" : ""));
        }
    }
    private string? SignUsbEndpoint(string device, string nonce, string endpoint)
    {
        lock (_gate)
            return _shutdown == null && !_usbLost && !_stop.IsCancellationRequested
                ? _trust?.SignUsbEndpoint(device, nonce, Fingerprint, endpoint) : null;
    }

    private bool _lanAdmissionSuspended;
    public bool LanAdmissionSuspended { get { lock (_gate) return _lanAdmissionSuspended; } }

    /// <summary>Fence new TLS sessions during a local metadata uncertainty without touching the active lease.</summary>
    public bool SetLanAdmissionSuspended(bool suspended)
    {
        lock (_gate)
        {
            if (_usb != null || _shutdown != null || _lanAdmissionSuspended == suspended) return false;
            _lanAdmissionSuspended = suspended;
            if (suspended)
            {
                _bootstrap = null;
                _pairUntil = 0;
            }
            return true;
        }
    }

    public (string Text, long ExpiresUs)? OpenPairing(IPAddress address)
    {
        lock (_gate)
        {
            if (_listener == null || _shutdown != null || _lanAdmissionSuspended || _stop.IsCancellationRequested || _active != null) return null;
            _output.Disarm();
            _credential = null;
            _bootstrap = Wire.Token(); _pairUntil = Math.Max(_pairUntil + 1, MonoClock.Us + 60_000_000);
            _failedPairingInvitation = 0;
            _message = "Scan this QR in DriveBench within 60 seconds";
            string link = _usb == null ? "" : "&link=usb";
            string host = address.IsIPv6LinkLocal ? new IPAddress(address.GetAddressBytes()).ToString() : address.ToString();
            return ($"drivebench://pair?v=1&host={host}&port={ControlPort}&pin={Fingerprint}&token={_bootstrap}{link}", _pairUntil);
        }
    }
    public bool CancelPairing(long expiresUs)
    {
        lock (_gate)
        {
            // A delayed cancel must never revoke a different invitation or an established session.
            if (_active != null || _bootstrap == null || _pairUntil != expiresUs) return false;
            _bootstrap = null;
            _pairUntil = 0;
            _message = "Pairing cancelled";
            return true;
        }
    }

    public void StopInput(string reason, bool includeTiming = false, string? timingDetail = null, bool terminal = false)
    {
        lock (_gate) StopInputLocked(reason, includeTiming, timingDetail, terminal);
    }

    private void ReceiveFailed(Exception failure)
    {
        lock (_gate) StopInputLocked("Wi-Fi receive worker stopped", true, null, true, failure);
    }

    private void StopInputLocked(string reason, bool includeTiming, string? timingDetail, bool terminal,
        Exception? failure = null)
    {
        var session = _active;
        bool first = session != null && !session.Input.Faulted;
        bool freeze = timingDetail != null || first && (includeTiming || session!.Input.Armed);
        var evidence = freeze ? CaptureReceive() : default;
        if (first) session!.Input.Disarm(reason, terminal);
        _output.Disarm();
        if (first) Notify(session!);

        // Keep the session gate for the final TLS reason. The signalled pump never needs it.
        if (failure != null)
        {
            string detail = failure is SocketException socket ? socket.SocketErrorCode.ToString() : failure.GetType().Name;
            reason = $"{reason} ({detail}); reopen receiver";
        }
        if (first || session == null) _message = reason;
        if (freeze) FreezeReceive(timingDetail == null ? reason : $"{reason} ({timingDetail})", evidence);
        if (first && includeTiming)
            session!.Input.AnnotateInterruption(session.Diagnostics.Explain(reason, evidence.Now));
    }
    private bool AcceptOutputEvent(IOutputOwner owner, string kind)
    {
        if (_stop.IsCancellationRequested) return false;
        if (ReferenceEquals(_output, owner) || (_output is OutputSlot slot && slot.Owns(owner))) return true;
        FreezeReceive($"Ignored {kind} from non-current output {(owner as HostConnection)?.Identity}");
        return false;
    }

    public void OutputHostInterrupted(IOutputOwner owner, string reason, string timingDetail)
    {
        lock (_gate)
        {
            if (!AcceptOutputEvent(owner, "interruption")) return;
            if (_active == null)
                FreezeReceive($"{reason} ({timingDetail})");
            else if (_active is { } session && !session.Input.Armed && !session.Input.Recovering)
            {
                ClearWaitingOutputProof(session);
                FreezeReceive($"{reason} ({timingDetail})");
            }
            else ReleaseController(_active, reason, timingDetail);
        }
    }
    // Only replaceable output loss permits a return to automatic neutral activation.
    // A normal input-recovery challenge could resume a held pedal on a different device.
    private void ReleaseController(Session session, string reason, string? detail = null)
    {
        long now = MonoClock.Us;
        if (!session.Input.Clock.Valid(now) ||
            session.Input.Recovering && now >= session.Input.RecoveryUntilUs)
        {
            ExpireInput(session, now);
            return;
        }
        bool replaceable = session.AutomaticControls && _output is OutputSlot && !session.DisconnectRequested;
        session.OutputReleasePending = replaceable;
        StopInputLocked(reason, true, detail, terminal: !replaceable);
    }

    public void RecordOutputLifecycle(string message)
    { lock (_gate) if (!_stop.IsCancellationRequested) FreezeReceive(message); }

    public void DisconnectPhone(string reason = "Disconnected on the PC")
    {
        lock (_gate)
        {
            if (_active is not { } session || session.DisconnectRequested) return;
            session.DisconnectRequested = true;
            session.DisconnectedOnPc = reason == "Disconnected on the PC";
            StopInput(reason, includeTiming: true, terminal: true);
        }
    }

    // Re-check at the transition boundary: a TLS Arm may have won after the UI poll.
    public bool TryPrepareOutputRecovery(Action detach, bool allowArmed = false)
    {
        lock (_gate)
        {
            if (!allowArmed && _active is { } active && (active.Input.Armed || active.Input.Recovering)) return false;
            if (_active is { } waiting && !waiting.Input.Armed && !waiting.Input.Recovering)
            {
                ClearWaitingOutputProof(waiting);
                FreezeReceive("Replacing PC controller while phone is released");
            }
            else if (_active != null) ReleaseController(_active, "PC controller output interrupted");
            detach(); // Output becomes unavailable before any concurrent arm can be accepted.
            return true;
        }
    }
    private void ClearWaitingOutputProof(Session session, bool clockLoss = false)
    {
        // A released phone can keep its network epoch. The replacement has its own Host epoch,
        // and Arm still needs a new admitted neutral packet and a completed neutral Host report.
        long now = MonoClock.Us;
        session.Input.InvalidateNeutral(now, clockLoss);
        if (session.GameButton.Retire(now) && clockLoss) _output.Disarm();
        session.FeedbackGeneration++;
        int invalidated = session.FeedbackCadence.Invalidate(0, false);
        for (int i = 0; i < invalidated; i++) RecordScheduler(4, session.Id);
        if (!clockLoss) Notify(session);
    }

    public void InstallOutput(IOutputOwner owner)
    {
        lock (_gate)
        {
            if (_stop.IsCancellationRequested) throw new OperationCanceledException();
            if (_output is not OutputSlot slot) throw new InvalidOperationException("Receiver output is not replaceable.");
            if (_active is { } active && (active.Input.Armed || active.Input.Recovering))
                throw new InvalidOperationException("Release controls before installing a replacement.");
            slot.Replace(owner);
            if (_active is { } waiting && !waiting.Input.Armed && !waiting.Input.Recovering)
                ClearWaitingOutputProof(waiting);
        }
    }
    public ReceiverView View => ReadView(out _);

    public ReceiverView ReadView(out OutputAvailability availability)
    {
        lock (_gate)
        {
            availability = _output.Availability;
            if (_active is not { } s)
            {
                string message = _message ?? (availability.CanArm ? "Waiting for phone" : availability.Reason);
                return new(message,
                    false, false, false, 0, 0, 0, 0)
                {
                    PairingExpiresUs = _pairUntil,
                    PairingAttemptFailed = _pairUntil != 0 && _pairUntil == _failedPairingInvitation,
                    PreviousPhoneEnded = _previousPhoneEnded,
                    DisconnectedOnPc = _disconnectedOnPc
                };
            }
            long now = MonoClock.Us;
            bool sync = s.Samples >= 8 && s.Input.Clock.Valid(now);
            return new(ConnectionReason(s, sync, availability), true, s.Input.Armed, sync, s.Input.Epoch,
                sync ? s.Input.Clock.Uncertainty(now) / 1000 : 0, s.Input.Sequence, _output.AppliedNetworkSequence, s.Input.Recovering)
            {
                AcceptedSequence = s.AcceptedSequence, PhoneName = s.WelcomeSent ? s.PhoneName : null, Authenticating = !s.WelcomeSent,
                Resuming = s.Resuming, ControlsInterrupted = s.Input.Faulted || s.DisconnectRequested,
                WaitingForNeutralProof = s.AutomaticControls && sync && availability.CanArm && !s.Input.Armed && !s.Input.Recovering &&
                    !s.Input.Faulted && !s.Input.PostureSuspended && s.Input.LastNeutralUs == 0
            };
        }
    }
    private static string ConnectionReason(Session session, bool sync, OutputAvailability output)
    {
        // Preserve the first stop cause while the output performs its neutral handshake.
        if (session.Input.Recovering || (!session.Input.Armed && session.Input.Faulted)) return session.Input.Reason;
        if (!output.Ready || output.VerificationWarning || (!session.Input.Armed && !output.CanArm)) return output.Reason;
        if (!sync) return "Synchronizing clocks with the phone";
        return session.Input.Reason;
    }
    private async Task AcceptLoop()
    {
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                var client = await _listener!.AcceptTcpClientAsync(_stop.Token);
#if DB11
                Latency.Experiment?.Window?.Connecting();
#endif
                if (!_slots.Wait(0))
                {
                    client.Dispose();
                    continue;
                }
                Task task = Task.Run(async () =>
                {
                    try { await Serve(client); }
                    finally
                    {
                        try { client.Dispose(); }
                        finally { _slots.Release(); }
                    }
                });
                lock (_clients) { _clients.RemoveAll(t => t.IsCompleted); _clients.Add(task); }
                await Task.Delay(100, _stop.Token); // cap unauthenticated TLS work, independently of UDP
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or SocketException or ObjectDisposedException)
        {
            if (!_stop.IsCancellationRequested)
            {
                lock (_gate) { _controlListenerFailed = true; }
                if (_usb != null) UsbInterfaceLost();
                else StopInput("Control listener stopped; reopen receiver", terminal: true);
                RecordConnectionEvent("listener-accept", ex);
            }
        }
    }
    private static uint Ipv4Number(IPAddress address)
    {
        Span<byte> bytes = stackalloc byte[4];
        if (!address.TryWriteBytes(bytes, out int length) || length != bytes.Length)
            throw new ArgumentException("Expected an IPv4 address.", nameof(address));
        return BinaryPrimitives.ReadUInt32BigEndian(bytes);
    }

    private async Task Serve(TcpClient client)
    {
        Session? session = null;
        X509Certificate2? serverCertificate = null;
        int controlStage = 1;
        long invitationAttempt = 0;
        FlightRecording.Record(FlightKind.CONTROL, MonoClock.Us, a: controlStage, reason: FlightReason.START);
        try
        {
            client.NoDelay = true;
            var address = ((IPEndPoint)client.Client.RemoteEndPoint!).Address;
            if (_usb is { } usb)
            {
                if (!usb.Allows(address)) return;
                usb.Configure(client.Client);
            }
            else if (_lanSubnet is { } lan &&
                (address.AddressFamily != AddressFamily.InterNetwork || (Ipv4Number(address) & lan.Mask) != lan.Subnet))
                return;
            lock (_gate)
            {
                if (_stop.IsCancellationRequested || _lanAdmissionSuspended) return;
                MaintainCertificate(DateTimeOffset.UtcNow);
                // Schannel uses the Receiver's OS-backed key. Retain the original key until
                // each TLS worker exits, including a pending exchange during renewal.
                serverCertificate = _certificate;
                _certificateUsers[serverCertificate] = _certificateUsers.GetValueOrDefault(serverCertificate) + 1;
            }
            using var tls = new SslStream(client.GetStream(), false);
            using var auth = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token); auth.CancelAfter(TimeSpan.FromSeconds(30));
            await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
            { ServerCertificate = serverCertificate, EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13, ClientCertificateRequired = false }, auth.Token);
            controlStage = 2;
            FlightRecording.Record(FlightKind.CONTROL, MonoClock.Us, a: controlStage, reason: FlightReason.ACCEPTED);
            var controlReader = new ControlFraming.Reader();
            JsonElement hello = await controlReader.ReadAsync(tls, auth.Token);
            if (hello.GetProperty("v").GetInt32() != 1 || !hello.TryGetProperty("recovery", out var recovery) || recovery.GetInt32() != 4)
            {
                const string incompatible = "Update Android and the Windows Receiver from the same DriveBench release";
                lock(_gate) _message=incompatible;
                await ControlFraming.WriteAsync(tls,new { type="error", code="incompatible", reason=incompatible },auth.Token);
                return;
            }
            bool requestsUsb = hello.TryGetProperty("link", out var link) &&
                link.ValueKind == JsonValueKind.String && link.GetString() == "usb";
            if (requestsUsb != (_usb != null))
            {
                await ControlFraming.WriteAsync(tls, new { type = "error", code = "transport",
                    reason = "Choose matching connection types on the phone and Receiver" }, auth.Token);
                return;
            }
            bool buttons = hello.TryGetProperty("gameButton", out var buttonVersion) &&
                buttonVersion.ValueKind == JsonValueKind.Number && buttonVersion.TryGetInt32(out int version) && version == 2;
            bool digital = buttons && _output.SupportsDigital && hello.TryGetProperty("digitalButtons", out var capability) &&
                capability.ValueKind == JsonValueKind.Number && capability.TryGetInt32(out int extended) && extended == 1;
            bool automatic = hello.TryGetProperty("automaticControls", out var controlsVersion) &&
                controlsVersion.ValueKind == JsonValueKind.Number && controlsVersion.TryGetInt32(out int controls) && controls == 1;
            bool posture = automatic && hello.TryGetProperty("posture", out var postureVersion) &&
                postureVersion.ValueKind == JsonValueKind.Number && postureVersion.TryGetInt32(out int postureValue) && postureValue == 1;
            string presented = hello.GetProperty("token").GetString() ?? "";
            bool resume = hello.GetProperty("resume").GetBoolean();
            string? phoneName = hello.GetProperty("name").GetString();
            bool persistent = hello.TryGetProperty("auth", out var authVersion);
            if (persistent && (authVersion.GetInt32() != 2 || _trust == null))
                throw new InvalidDataException("Persistent authentication requires a matching receiver");
            string deviceId = persistent && resume ? hello.GetProperty("device").GetString() ?? "" : "";
            string nonce = "", proof = "";
            if (persistent && resume)
            {
                lock (_gate)
                    if (_active != null || !_trust!.Contains(deviceId)) throw new InvalidDataException("Reconnect rejected");
                nonce = Wire.Token();
                await ControlFraming.WriteAsync(tls, new { type = "challenge", auth = 2, nonce, link = _usb != null ? "usb" : "wifi" }, auth.Token);
                var response = await controlReader.ReadAsync(tls, auth.Token);
                if (response.GetProperty("type").GetString() != "proof") throw new InvalidDataException("Invalid reconnect proof");
                proof = response.GetProperty("proof").GetString() ?? "";
            }
            string credential;
            lock (_gate)
            {
                auth.Token.ThrowIfCancellationRequested();
                if (_shutdown != null || _lanAdmissionSuspended) return;
                if (!ReferenceEquals(serverCertificate, _certificate))
                    throw new InvalidDataException("TLS certificate changed during handshake");
                if (_active != null)
                {
                    if (resume && Wire.EqualToken(presented, _credential))
                        FreezeReceive("Reconnect deferred while the previous control session is still active");
                    throw new InvalidDataException("Receiver already has a phone");
                }
                bool valid = resume
                    ? persistent ? _trust!.Verify(deviceId, nonce, Fingerprint, proof) : Wire.EqualToken(presented, _credential)
                    : MonoClock.Us < _pairUntil && Wire.EqualToken(presented, _bootstrap);
                if (!valid) throw new InvalidDataException("Pairing expired; scan a new QR");
                if (!resume) invitationAttempt = _pairUntil;
                if (persistent && resume) _trust!.RememberName(deviceId, phoneName);
                if (persistent && !resume)
                {
                    string? proposedId = hello.TryGetProperty("enrollDevice", out var idField) ? idField.GetString() : null;
                    string? proposedSecret = hello.TryGetProperty("enrollCredential", out var secretField) ? secretField.GetString() : null;
                    var trusted = _trust!.Enroll(phoneName, proposedId, proposedSecret);
                    deviceId = trusted.Id;
                    credential = trusted.Secret;
                }
                else credential = persistent ? "" : _credential ?? Wire.Token();
                // A valid invitation grants one session. Check and consume it before releasing the gate.
                _bootstrap = null; _pairUntil = 0;
                if (!persistent) _credential = credential;
                session = new Session(_stop.Token, address) { PhoneName = string.IsNullOrWhiteSpace(phoneName) ? null : TrustedDeviceStore.FriendlyName(phoneName), ButtonProtocol = buttons, Digital = digital ? new() : null, AutomaticControls = automatic, PostureProtocol = posture, Resuming = resume }; session.Input.RecoveryEnabled = true; if (session.Id == 0) session.Id = 1;
                _active = session; _output.Disarm();
                FreezeReceive((resume ? "Phone reconnected" : "Phone paired") + (_usb == null ? "" : " over USB"));
                FlightRecording.Record(FlightKind.SESSION, MonoClock.Us, session.Id, session.Input.Epoch,
                    flags: resume ? 1 : 0, reason: FlightReason.START);
            }
            controlStage = 3;
            await ControlFraming.WriteAsync(tls, new { type = "welcome", v = 1, session = session.Id, inputPort = InputPort,
                inputKey = Convert.ToBase64String(session.InKey), statusKey = Convert.ToBase64String(session.OutKey), credential,
                auth = persistent ? 2 : 1, device = deviceId,
                receiverVersion = Version, link = _usb != null ? "usb" : "wifi", recovery = 4, sourceHoldUs = InputTiming.SourceHoldUs, recoveryWindowUs = Admission.RecoveryWindowUs, recoveryPolicy = Admission.RecoveryPolicy, inputBytes = buttons ? InputPacket.ButtonSize : InputPacket.Size, gameButton = buttons ? 2 : 0, digitalButtons = digital ? 1 : 0, digitalInputBytes = digital ? DigitalPacket.Size : 0, automaticControls = automatic ? 1 : 0, posture = posture ? 1 : 0, statusBytes = 80, inputHz = 60, movementRateHints = buttons ? 1 : 0, movementRateMax = buttons ? 500 : 0, uiMaxUs = 50_000, sensorMaxUs = 50_000 }, auth.Token);
            lock (_gate)
            {
                session.WelcomeSent = true;
                if (persistent && ReferenceEquals(_active, session))
                {
                    _lastAuthenticatedPhone = deviceId;
                    _trust!.Authenticated(deviceId);
                }
            }
            using var controlWriter = new ControlFraming.EstablishedWriter();
            var tick = new Tick();
            var ack = new Acknowledgement();
            while (!session.Stop.IsCancellationRequested)
            {
                using var step = CancellationTokenSource.CreateLinkedTokenSource(session.Stop.Token); step.CancelAfter(TimeSpan.FromSeconds(2));
                long pc1 = MonoClock.Us;
                tick.pc1 = pc1;
                await controlWriter.WriteAsync(tls, tick, step.Token);
                controlStage = 4;
                bool terminal;
                var reply = await controlReader.ReadAsync(tls, step.Token, timestamp: true, acknowledged: session.LastCommand);
#if DB11
                using (Measure("tls-control"))
                {
#endif
                // Preserve the recorder's historical post-parse boundary.
                long parsed = FlightRecording.Enabled ? MonoClock.Us : 0;
                var idle = controlReader.Idle;
                string command = idle?.Command ?? "none";
                if (!idle.HasValue)
                {
                    var commandValue = reply.GetProperty("command");
                    if (commandValue.ValueKind != JsonValueKind.String || !commandValue.ValueEquals("none"u8))
                        command = commandValue.GetString() ?? "none";
                }
                long id = idle?.Request ?? reply.GetProperty("request").GetInt64();
                lock (_gate)
                {
                    if (!ReferenceEquals(_active, session)) break;
                    ObserveClock(session, pc1, idle?.Phone2 ?? reply.GetProperty("phone2").GetInt64(),
                        idle?.Phone3 ?? reply.GetProperty("phone3").GetInt64(), controlReader.ReceivedUs);
                    ExpireInput(session, MonoClock.Us);
                    if (id > session.LastCommand && !session.DisconnectRequested &&
                        !(session.AutomaticControls && session.Input.Faulted))
                    {
                        session.LastCommand = id;
                        if (command == "stop")
                        {
                            bool armed = session.Input.Armed;
                            var evidence = armed ? CaptureReceive() : default;
                            session.Input.Disarm("Controls released");
                            _output.Disarm();
                            if (armed) FreezeReceive("Phone requested neutral output over TLS", evidence);
                        }
                        else if (session.PostureProtocol && command == "posture-stop")
                        {
                            bool ready = _output.Ready;
                            long decision = MonoClock.Us;
                            if ((session.Input.Armed || session.Input.Recovering) && !session.Input.Clock.Valid(decision))
                                ExpireInput(session, decision);
                            else
                            {
                                if (!reply.TryGetProperty("epoch", out var expected) || !expected.TryGetUInt32(out uint epoch) ||
                                    !session.Input.SuspendPosture(epoch, decision, ready))
                                    session.Input.Disarm("Posture suspension unavailable; controls released");
                                _output.Disarm();
                            }
                        }
                        else if (session.PostureProtocol && command == "posture-arm")
                        {
                            if (session.Samples >= 8 && reply.TryGetProperty("epoch", out var expected) &&
                                expected.TryGetUInt32(out uint epoch))
                            {
                                bool canArm = _output.CanArm;
                                if (session.Input.ReacquirePosture(epoch, MonoClock.Us, canArm))
                                    session.Diagnostics.ResetRejection();
                            }
                        }
                        else if (command == "suspend")
                        {
                            if(session.Input.Armed && session.Input.SuspendInput(MonoClock.Us,"Phone requested temporary neutral")) _output.Disarm();
                        }
                        else if (command == "arm" && session.Samples >= 8)
                        {
                            bool expectedEpoch = !session.AutomaticControls ||
                                (reply.TryGetProperty("epoch", out var requested) && requested.TryGetUInt32(out uint epoch) && epoch == session.Input.Epoch);
                            if (expectedEpoch && !session.Input.Armed && !session.Input.Recovering)
                            {
                                bool gyro = reply.GetProperty("gyro").GetBoolean();
                                bool canArm = _output.CanArm;
                                if (session.Input.Arm(gyro, MonoClock.Us, canArm))
                                    session.Diagnostics.ResetRejection();
                            }
                        }
                        else if (command != "none" && command != "arm") throw new InvalidDataException("Unsupported command");
                    }
                    var availability = _output.Availability;
                    // Failure may be visible before the Interrupted callback obtains this gate.
                    if (!availability.Ready && _output is OutputSlot && (session.Input.Armed || session.Input.Recovering))
                        ReleaseController(session, availability.Reason);
                    bool real = _output.Status.RealDriver;
                    long ackTime = MonoClock.Us;
                    bool valid = session.Input.Clock.Valid(ackTime);
                    if (!valid) ExpireInput(session, ackTime);
                    terminal = session.DisconnectRequested || session.AutomaticControls && session.Input.Faulted;
                    bool sync = session.Samples >= 8 && valid;
                    while(session.Changed.Wait(0)) { } // This ACK includes all transitions observed under the gate.
                    FlightRecording.Record(FlightKind.CONTROL, MonoClock.Us, session.Id, session.Input.Epoch,
                        a: id, b: parsed - pc1, c: session.Input.RecoveryCount, d: session.LastCommand,
                        flags: (session.Input.Armed ? 1 : 0) | (session.Input.Recovering ? 2 : 0) |
                            (sync ? 4 : 0) | (availability.Ready ? 8 : 0),
                        reason: command switch { "arm" => FlightReason.ARM, "stop" => FlightReason.STOP,
                            "suspend" => FlightReason.SUSPEND, _ => FlightReason.NONE });
                    // Even a fast replacement must expose the release before it can grant readiness.
                    bool released = session.OutputReleasePending;
                    session.OutputReleasePending = false;
                    ack.epoch = session.Input.Epoch;
                    ack.armed = session.Input.Armed;
                    ack.recovering = session.Input.Recovering;
                    ack.recoveries = session.Input.RecoveryCount;
                    ack.postureSuspended = session.Input.PostureSuspended;
                    ack.sync = sync;
                    ack.ready = !released && availability.Ready && (session.Input.Armed || availability.CanArm);
                    ack.real = real;
                    ack.command = session.LastCommand;
                    ack.terminal = terminal;
                    ack.closeCause = session.ClosingOnPc ? "receiverClosing" : null;
                    ack.reason = ConnectionReason(session, sync, availability);
                }
#if DB11
                }
#endif
                controlStage = 5;
                await controlWriter.WriteAsync(tls, ack, step.Token);
                if (terminal) break;
                await session.Changed.WaitAsync(TimeSpan.FromMilliseconds(session.Samples < 8 ? 5 : 100),session.Stop.Token);
            }
        }
        catch (Exception ex) when (ex is IOException or SocketException or AuthenticationException or OperationCanceledException or InvalidDataException or JsonException or KeyNotFoundException or InvalidOperationException or TimeoutException or FormatException or CryptographicException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            lock (_gate) EndControlSession(session, ex);
            if (controlStage <= 3 && !_stop.IsCancellationRequested)
            {
                string detail = ex is InvalidDataException ? $": {ex.Message}" : "";
                lock (_gate)
                {
                    if (_pairUntil != 0 && _pairUntil == invitationAttempt && _active == null)
                        _failedPairingInvitation = invitationAttempt;
                    LastHandshakeFailure = $"Control stage {controlStage}: {ex.GetType().Name}{detail}";
                    FreezeReceive(LastHandshakeFailure);
                }
            }
            bool intentional = _stop.IsCancellationRequested || session?.Stop.IsCancellationRequested == true;
            if (!intentional) RecordConnectionEvent(controlStage < 4 ? $"control-{controlStage}" : "authenticated-control-failure", ex);
            FlightRecording.Record(FlightKind.CONTROL, MonoClock.Us, session?.Id ?? 0, a: controlStage,
                reason: ex switch
                {
                    AuthenticationException => FlightReason.AUTHENTICATION,
                    SocketException or IOException when ex is not EndOfStreamException => FlightReason.SOCKET,
                    OperationCanceledException or TimeoutException => intentional ? FlightReason.CANCELLED : FlightReason.TIMEOUT,
                    EndOfStreamException => FlightReason.END,
                    _ => FlightReason.REJECTED
                }, incident: !intentional);
        }
        finally
        {
            lock (_gate)
            {
                EndControlSession(session, null);
                if (serverCertificate != null)
                {
                    if (_certificateUsers[serverCertificate] == 1)
                    {
                        _certificateUsers.Remove(serverCertificate);
                        if (!ReferenceEquals(serverCertificate, _certificate)) serverCertificate.Dispose();
                    }
                    else _certificateUsers[serverCertificate]--;
                }
            }
            if (session != null) { session.ControlEnded.TrySetResult(); session.Stop.Cancel(); session.Stop.Dispose(); session.Changed.Dispose(); CryptographicOperations.ZeroMemory(session.InKey); CryptographicOperations.ZeroMemory(session.OutKey); }
        }
    }
    // Both exceptional and ordinary TLS exits. An old finally cannot disarm a successor.
    private void EndControlSession(Session? session, Exception? error)
    {
        if (session == null || !ReferenceEquals(_active, session)) return;
#if DB11
        Latency.Experiment?.Window?.Stop();
#endif
        var evidence = CaptureReceive();
        if (session.WelcomeSent)
        {
            _previousPhoneEnded = true;
            _disconnectedOnPc = session.DisconnectedOnPc;
        }
        _active = null;
        _output.Disarm();
        Retire(session);
        _message = "Phone disconnected · Reconnect on the phone";
        string endReason = error?.GetType().Name ?? "retired";
        FreezeReceive("Phone control session ended (" + endReason + ")", evidence);
        FlightRecording.Record(FlightKind.SESSION, MonoClock.Us, session.Id, session.Input.Epoch, reason: FlightReason.END);
    }

    private void ProcessDatagram(byte[] buffer, DatagramSource endpoint, long receivedUs)
    {
        bool wakeFeedback = false;
        long waiting = MonoClock.Us, entered=waiting, decoded=waiting, admitted=waiting, published=waiting;
        _admissionTrace?.ProcessEntered(waiting);
        _ingress!.Stage("gate");
        lock (_gate)
        {
            entered = MonoClock.Us; decoded=admitted=published=entered;
            var s = _active;
            _ingress.Stage("auth");
            if (s != null && !s.DisconnectRequested && !(s.AutomaticControls && s.Input.Faulted) &&
                (endpoint with { Port = 0 }) == s.PeerAddress &&
                (s.Endpoint == null || s.Endpoint.Value.Port == endpoint.Port) && (buffer.Length != DigitalPacket.Size || s.Digital != null) && InputPacket.TryDecode(buffer, s.InKey, out var packet) && packet.ButtonProtocol == s.ButtonProtocol && (!packet.PostureProof || s.PostureProtocol))
            {
                decoded = MonoClock.Us;
                _ingress.Stage("admission");
                uint before = s.Input.Epoch; bool wasArmed = s.Input.Armed, wasRecovering = s.Input.Recovering;
                bool firstPostureProof = packet.PostureProof && !s.Input.HasPostureProof;
                // Output gates can block. Use one snapshot for movement and buttons,
                // then judge original sender timestamps at the admission boundary.
                var availability = _output.Availability;
                long now = MonoClock.Us;
                bool accepted = s.Input.Accept(packet, s.Id, now, out long deadline, availability.CanArm);
                admitted = MonoClock.Us;
                bool changedEpoch = before != s.Input.Epoch;
                if (changedEpoch)
                {
                    _output.Disarm();
                    Notify(s);
                }
                if (accepted && firstPostureProof) Notify(s);
                FlightRecording.Record(FlightKind.INPUT_ARRIVAL, receivedUs, s.Id, packet.Epoch, packet.Sequence,
                    a: packet.SentUs, b: packet.SampleUs, c: packet.UiAgeUs, d: packet.SensorAgeUs, flags: packet.Flags);
                FlightRecording.Record(FlightKind.INPUT_ADMISSION, admitted, s.Id, s.Input.Epoch, packet.Sequence,
                    a: waiting - receivedUs, b: entered - waiting, c: decoded - entered, d: admitted - decoded,
                    flags: RejectionCode(s.Input.LastRejection),
                    reason: accepted ? FlightReason.ACCEPTED : FlightReason.REJECTED,
                    incident: admitted - receivedUs > 25_000);
                if (changedEpoch)
                {
                    if (Latency.Compact)
                        Latency.Add(new(LatencyTrace.Stage.SafetyEvent, s.Id, packet.Sequence, null, admitted,
                            before, s.Input.Epoch, Flags: packet.Stop ? 2 : s.Input.Recovering ? 3 : 4));
                    FlightRecording.Record(FlightKind.RECOVERY, admitted, s.Id, s.Input.Epoch, packet.Sequence,
                        a: before, b: deadline, flags: RejectionCode(s.Input.LastRejection),
                        reason: packet.Stop ? FlightReason.STOP : s.Input.Recovering ? FlightReason.SUSPEND : FlightReason.EXPIRED,
                        incident: wasArmed && !packet.Stop);
                    if(wasArmed) FreezeReceive(s.Input.Reason + $" packet={packet.Sequence} socket-us={receivedUs}");
                    if(s.Input.Faulted) s.Input.AnnotateInterruption(s.Diagnostics.Explain(s.Input.Reason,now));
                }
                if(!wasArmed && s.Input.Armed) {
                    if (Latency.Compact)
                        Latency.Add(new(LatencyTrace.Stage.SafetyEvent, s.Id, packet.Sequence, null, admitted, Flags: 5));
                    FlightRecording.Record(FlightKind.RECOVERY, admitted, s.Id, s.Input.Epoch, packet.Sequence,
                        reason: FlightReason.RECOVERED);
                    FreezeReceive("Automatically recovered from fresh input");Notify(s);
                }
                s.Diagnostics.Observe(now,accepted,s.Input.LastRejection);
                _ingress.Stage("output");
                bool tracePacket = packet.Session == s.Id && Latency.HasRoom;
                DigitalFrame? update = null;
                if (s.ButtonProtocol && packet.Session == s.Id && packet.Epoch == s.Input.Epoch)
                {
                    // A fresh foreground tap while idle never needs a gyro sample or a driving lease.
                    bool idleProof = !s.Input.PostureSuspended && !packet.PostureProof && !s.Input.Armed && !packet.Armed && packet.Neutral &&
                        (packet.Flags & 2) != 0 && packet.UiAgeUs <= 50_000 &&
                        now >= receivedUs && now - receivedUs < 40_000;
                    bool ready = (packet.GameTapUs > 0 || buffer.Length == DigitalPacket.Size) &&
                        s.Samples >= 8 && before == s.Input.Epoch && !wasRecovering && !s.Input.Recovering &&
                        !s.Input.Faulted && (s.Input.Armed ? accepted && availability.Ready : idleProof && availability.CanArm);
                    if (s.Digital != null)
                    {
                        update = s.Digital.Observe(packet, buffer, s.Input.Clock, now,
                            ready && s.Input.Armed && packet.Armed && s.Endpoint != null, ready, s.GameButton);
                        if (update?.Pulses > 0) s.PinEndpoint(endpoint.Port);
                    }
                    if (buffer.Length != DigitalPacket.Size)
                    {
                        var command = s.GameButton.Observe(packet, s.Input.Clock, now, ready, out long gameButtonDeadline);
                        if (command == GameButtonCommand.Pulse)
                        {
                            s.PinEndpoint(endpoint.Port);
                            if (update == null) _output.PulseGameButton(gameButtonDeadline);
                            else
                            {
                                // Retire Truck and deliver a new Standard Menu press atomically.
                                update.Pulses = XboxButtons.Start;
                                update.Until[4] = MonoClock.Ticks(gameButtonDeadline);
                            }
                        }
                        else if (command == GameButtonCommand.Cancel) _output.CancelGameButton();
                    }
                }
#if DB11
                if (tracePacket && update != null && Latency.Experiment is { } digitalTrace)
                    digitalTrace.Record(new(LatencyTrace.Stage.DigitalUpdate, s.Id, packet.Sequence, null,
                        admitted, update.Held, update.Pulses, update.Cancel, update.Begins, unchecked((long)update.Revision)));
#endif
                if (accepted)
                {
                    s.AcceptedSequence = packet.Sequence;
                    if (s.Endpoint == null && !packet.Armed && packet.Neutral) s.PinEndpoint(endpoint.Port);
                    if (s.Endpoint != null && packet.Armed && s.Input.Armed)
                    {
                        if (packet.RateHint != 0)
                        {
                            _output.PublishAtRate(packet.RateHint, update, packet.Report, deadline, packet.Sequence,
                                s.Id, Latency.Compact ? admitted : 0);
                            update = null;
                        }
                        else if (update != null)
                        {
                            _output.PublishDigital(update, packet.Report, deadline, packet.Sequence, s.Id, Latency.Compact ? admitted : 0);
                            update = null;
                        }
                        else if (Latency.Compact) _output.Publish(packet.Report, deadline, packet.Sequence, s.Id, admitted);
                        else _output.Publish(packet.Report, deadline, packet.Sequence, s.Id);
                    }
                    published = MonoClock.Us;
                }
                if (update != null) _output.PublishDigital(update, default, 0, 0, 0, 0);
                if (tracePacket)
                {
                    long lower = 0, upper = 0;
                    bool needOffset = !Latency.Compact;
#if DB11
                    if (Latency.Experiment is { } recording)
                    {
                        if (accepted && packet.Armed && s.Input.Armed && s.Endpoint is { } peer)
                            recording.Window?.Activate(admitted, peer.Port);
                        needOffset = true;
                        var report = packet.Report;
                        recording.Record(new(LatencyTrace.Stage.Empty, s.Id, packet.Sequence, null,
                            packet.SentUs, packet.SentUs - packet.UiAgeUs, packet.SampleUs,
                            packet.Gyro ? packet.SentUs - packet.SensorAgeUs : 0,
                            report.Steering, report.Brake, report.Throttle, unchecked((int)packet.Epoch)));
                    }
#endif
                    bool offsetValid = needOffset && s.Input.Clock.TryGetDiagnosticOffset(admitted, out lower, out upper);
                    Latency.Add(new(LatencyTrace.Stage.Receiver, s.Id, packet.Sequence, null,
                        receivedUs, waiting, entered, decoded, admitted, lower, upper,
                        Flags: (accepted ? 1 : 0) | (offsetValid ? 2 : 0) | (packet.Armed ? 4 : 0) |
                            (RejectionCode(s.Input.LastRejection) << 8)));
                }
                bool paused = !s.Input.Armed && !s.Input.Recovering;
                int invalidated = s.FeedbackCadence.Invalidate(s.Input.Epoch, paused);
                for (int i = 0; i < invalidated; i++) RecordScheduler(4, s.Id);
                if (s.Endpoint != null && packet.Session == s.Id && packet.Epoch == s.Input.Epoch)
                {
                    bool neutral = paused && accepted && !packet.Armed && !packet.Stop && !packet.Suspend && packet.Neutral;
                    var candidate = new FeedbackCadence.Candidate(packet.Sequence, packet.Epoch, packet.SentUs,
                        now, MonoClock.Us, accepted, neutral);
                    wakeFeedback = s.FeedbackCadence.Offer(candidate, out bool coalesced);
                    RecordScheduler(neutral ? 1 : 0, s.Id, packet.Sequence);
                    if (coalesced)
                    {
                        RecordScheduler(5, s.Id, packet.Sequence);
                        if (Latency.Compact)
                            Latency.Add(new(LatencyTrace.Stage.FeedbackOverwrite, s.Id, packet.Sequence, null, 0));
                    }
                }
                published = MonoClock.Us;
            }
            else
            {
                decoded=admitted=published=MonoClock.Us;
                if (Latency.Compact)
                    Latency.Add(new(LatencyTrace.Stage.SafetyEvent, s?.Id ?? 0, 0, null, receivedUs, waiting, entered, decoded,
                        Flags: 1)); // Foreign or invalid input at the authentication boundary.
                FlightRecording.Record(FlightKind.INPUT_ADMISSION, admitted, s?.Id ?? 0, a: waiting - receivedUs,
                    b: entered - waiting, c: decoded - entered, reason: FlightReason.AUTHENTICATION);
            }
        }
        _ingress.Stages(entered-waiting, decoded-entered, admitted-decoded, published-admitted);
        if (wakeFeedback) WakeFeedback();
    }
    private ushort FeedbackFlags(Session s, long now, bool accepted) => (ushort)((s.Input.Armed ? 1 : 0) |
        (_output.Ready ? 2 : 0) | (s.Input.Faulted ? 4 : 0) |
        (s.Samples >= 8 && s.Input.Clock.Valid(now) ? 8 : 0) | (s.Input.Recovering ? 16 : 0) | (!accepted ? 32 : 0));

    private static long FeedbackNow() => MonoClock.Us;

    private void RecordFeedbackWait(int category, ulong session = 0, ulong sequence = 0,
        long entered = 0, long due = 0, long woke = 0, int error = 0)
    {
        if (Latency.Compact) Latency.Add(new(LatencyTrace.Stage.FeedbackDeadlineWait, session, sequence,
            null, entered, due, woke, error, Flags: category));
    }

    private async Task FeedbackLoop()
    {
        var stop = _stop.Token;
        using var native = _dedicatedFeedback && OperatingSystem.IsWindows() ? new NativeFeedbackSend(_udp!) : null;
        var key = new byte[32];
        var bytes = new byte[Wire.StatusSize]; // The feedback worker owns it until the send completes or drains.
        Latency.RecordFeedbackCadence(FeedbackCadence.StatusIntervalUs, FeedbackCadence.NeutralIntervalUs);
        using var preciseWait = _dedicatedFeedback ? new FeedbackDeadlineWait(_feedbackWake, stop, FeedbackNow) : null;
#if DB11
        var worker = new InterruptionWindow.Worker();
#endif
        RecordFeedbackWait(preciseWait?.HighResolution == true ? 0 : 1, error: preciseWait?.InitializationError ?? 0);
        if (_dedicatedFeedback)
        {
            FeedbackThreadId = Environment.CurrentManagedThreadId;
            Latency.RecordWorker("udp-feedback");
        }
        try
        {
            while (!stop.IsCancellationRequested)
            {
                Session? session;
#if DB11
                if (_dedicatedFeedback) worker.Sample(Latency.Experiment?.Window,"udp-feedback");
#endif
                FeedbackCadence.Candidate candidate;
                CancellationToken token = default;
                long due;
                lock (_gate)
                {
                    session = _active;
                    candidate = PendingFeedback(session, out due);
                    if (candidate.Sequence != 0) token = session!.Stop.Token;
                }

                long now = MonoClock.Us;
                if (candidate.Sequence == 0 || now < due)
                {
                    if (candidate.Sequence == 0)
                    {
                        if (_dedicatedFeedback) _feedbackWake.Wait(stop);
                        else await _feedbackWake.WaitAsync(stop).ConfigureAwait(false);
                    }
                    else
                    {
                        int previousFailure = preciseWait?.Failure ?? 0;
                        FeedbackDeadlineWait.Wake wake;
                        if (preciseWait != null) wake = preciseWait.Wait(due);
                        else
                        {
                            try
                            {
                                wake = await _feedbackWake.WaitAsync((int)((due - now + 999) / 1000), stop)
                                    .ConfigureAwait(false) ? FeedbackDeadlineWait.Wake.Work : FeedbackDeadlineWait.Wake.Timeout;
                            }
                            catch (OperationCanceledException) when (stop.IsCancellationRequested)
                            { wake = FeedbackDeadlineWait.Wake.Cancelled; }
                        }
                        long woke = MonoClock.Us;
                        RecordFeedbackWait(2 + (int)wake, session!.Id, candidate.Sequence, now, due, woke);
                        if (preciseWait is { Failure: not 0 } && previousFailure == 0)
                            RecordFeedbackWait(7, session.Id, candidate.Sequence, error: preciseWait.Failure);
                    }
                    continue;
                }

                try
                {
                    if (_beforeFeedbackSend != null)
                    {
                        if (_dedicatedFeedback) _beforeFeedbackSend(token).GetAwaiter().GetResult();
                        else await _beforeFeedbackSend(token).ConfigureAwait(false);
                    }

                    SocketAddress destination;
                    ushort flags;
                    uint generation;
                    ulong sequence, applied;
                    long picked, proofAgeLow = -1, proofAgeHigh = -1;
                    lock (_gate)
                    {
                        if (_active != session || stop.IsCancellationRequested || token.IsCancellationRequested) continue;
                        candidate = PendingFeedback(session, out due);
                        picked = MonoClock.Us;
                        if (candidate.Sequence == 0 || picked < due) continue;
                        if (session!.FeedbackCadence.Take(candidate))
                        {
                            RecordScheduler(5, session.Id, candidate.Sequence);
                            if (Latency.Compact)
                                Latency.Add(new(LatencyTrace.Stage.FeedbackCoalesced, session.Id, candidate.Sequence, null, 0));
                        }
                        destination = session.Endpoint!.Value.Address;
                        flags = FeedbackFlags(session, picked, candidate.Accepted);
                        generation = session.FeedbackGeneration;
                        applied = _output.AppliedNetworkSequence;
                        sequence = ++session.StatusSequence;
                        session.OutKey.CopyTo(key, 0);
                    }

                    long encoding = MonoClock.Us;
                    try
                    {
                        Wire.WriteStatus(bytes, session.Id, sequence, flags, candidate.Sequence, candidate.SentUs,
                            candidate.AdmittedUs, applied, key);
                    }
                    finally { CryptographicOperations.ZeroMemory(key); }
                    long encoded = MonoClock.Us;
                    FlightRecording.Record(FlightKind.FEEDBACK_ENCODED, encoded, session.Id, candidate.Epoch,
                        candidate.Sequence, sequence, b: encoded - encoding, c: BinaryPrimitives.ReadInt64LittleEndian(bytes.AsSpan(48)));
                    long attempted;
                    lock (_gate)
                    {
                        if (_active != session || session.Retired || session.DisconnectRequested ||
                            token.IsCancellationRequested || stop.IsCancellationRequested || session.Input.Epoch != candidate.Epoch || generation != session.FeedbackGeneration ||
                            FeedbackFlags(session, MonoClock.Us, candidate.Accepted) != flags)
                        {
                            RecordScheduler(4, session.Id, candidate.Sequence);
                            continue;
                        }
                        attempted = MonoClock.Us;
                        var next = session.FeedbackCadence.Peek(attempted, out long nextDue, out bool expired);
                        if (expired) RecordScheduler(4, session.Id);
                        if (!candidate.Neutral && next.Neutral && attempted >= nextDue)
                        {
                            RecordScheduler(5, session.Id, candidate.Sequence);
                            continue;
                        }
                        if (candidate.Neutral && attempted - candidate.AdmittedUs >= FeedbackCadence.MaximumProofResidenceUs)
                        {
                            RecordScheduler(4, session.Id, candidate.Sequence);
                            continue;
                        }
                        if (candidate.Neutral && Latency.Compact &&
                            session.Input.Clock.TryGetDiagnosticOffset(attempted, out long lower, out long upper))
                        {
                            proofAgeLow = attempted - candidate.SentUs - upper;
                            proofAgeHigh = attempted - candidate.SentUs - lower;
                        }
                        session.FeedbackCadence.StartAttempt(candidate, attempted);
                    }

                    token.ThrowIfCancellationRequested();
                    FlightRecording.Record(FlightKind.FEEDBACK_SEND_START, attempted, session.Id, candidate.Epoch,
                        candidate.Sequence, sequence, a: due, c: attempted - due, d: attempted - candidate.AdmittedUs, flags: flags);
                    if (OperatingSystem.IsWindows() && native != null)
                        native.Send(bytes, destination, token);
                    else if (_dedicatedFeedback)
                        _udp!.SendTo(bytes, SocketFlags.None, destination);
                    else
                        await _udp!.SendToAsync(bytes, SocketFlags.None, destination, token).ConfigureAwait(false);
                    long sent = MonoClock.Us;
                    if (Latency.HasRoom)
                        Latency.Add(new(LatencyTrace.Stage.FeedbackSent, session.Id, sequence, null,
                            candidate.AdmittedUs, attempted, sent, (long)candidate.Sequence, (long)applied, due, Flags: flags));
                    RecordScheduler(candidate.Neutral ? 3 : 2, session.Id, sequence,
                        attempted - candidate.OfferedUs, due - candidate.OfferedUs, attempted - due,
                        encoded - encoding, proofAgeLow, proofAgeHigh);
                    FlightRecording.Record(FlightKind.FEEDBACK_SEND_END, sent, session.Id, candidate.Epoch,
                        candidate.Sequence, sequence, a: sent - attempted, reason: FlightReason.ACCEPTED);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested || stop.IsCancellationRequested) { }
                catch (SocketException ex)
                {
                    RecordScheduler(6, session!.Id, candidate.Sequence);
                    lock (_gate)
                        if (_active == session && !stop.IsCancellationRequested)
                            FreezeReceive($"PC return feedback send failed ({ex.SocketErrorCode}); forward source deadline unchanged");
                }
                catch (ObjectDisposedException) when (stop.IsCancellationRequested) { }
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    // Under the Receiver gate, including immediately before encoding. Phase or
    // epoch changes can disqualify an observation while the worker is waiting.
    private FeedbackCadence.Candidate PendingFeedback(Session? session, out long due)
    {
        due = 0;
        if (session is null || session.Retired || session.DisconnectRequested ||
            session.Stop.IsCancellationRequested || session.AutomaticControls && session.Input.Faulted) return default;
        int invalidated = session.FeedbackCadence.Invalidate(session.Input.Epoch,
            !session.Input.Armed && !session.Input.Recovering);
        for (int i = 0; i < invalidated; i++) RecordScheduler(4, session.Id);
        var candidate = session.FeedbackCadence.Peek(MonoClock.Us, out due, out bool expired);
        if (expired) RecordScheduler(4, session.Id);
        return candidate;
    }
    // Serialized with UDP admission and supervision. Continuity is decided at
    // response receipt, not after waiting for the gate. Serve checks current
    // validity again before commands, even when Observe rejects this reply.
    private void ObserveClock(Session s, long pc1, long phone2, long phone3, long pc4)
    {
        if (s.Input.Clock.ExpiredAt(pc4)) ExpireInput(s, MonoClock.Us);
        s.Input.Clock.Observe(pc1, phone2, phone3, pc4);
#if DB11
        Latency.Experiment?.Record(new(LatencyTrace.Stage.ClockExchange, s.Id, (ulong)s.Samples, null, pc1, phone2, phone3, pc4));
#endif
        s.Samples++;
    }

    private void ExpireInput(Session s,long now)
    {
        if (!s.Input.Armed && !s.Input.Recovering && !s.Input.Faulted &&
            (s.Input.LastNeutralUs != 0 || s.Input.PostureSuspended || s.GameButton.MayBeHeld) &&
            !s.Input.Clock.Valid(now))
        {
            ClearWaitingOutputProof(s, clockLoss: true);
            return;
        }
        if(!s.Input.Expire(now)) return;
        _output.Disarm();Notify(s);
        FlightRecording.Record(FlightKind.RECOVERY, now, s.Id, s.Input.Epoch, reason: FlightReason.EXPIRED, incident: true);
        FreezeReceive(s.Input.Reason);
        s.Input.AnnotateInterruption(s.Diagnostics.Explain(s.Input.Reason,now));
    }
    private async Task WatchUsb(UsbReceiverBinding usb)
    {
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(500));
            while (await timer.WaitForNextTickAsync(_stop.Token))
            {
#if DB11
                using var measurement = Measure("usb-poll");
                long check = LatencyTrace.NowUs;
                bool available = usb.IsAvailable();
                if (Latency.Experiment?.Window?.Running == true)
                    Latency.Experiment.Record(new(LatencyTrace.Stage.UsbCheck, 0, 0, null, check, LatencyTrace.NowUs, Flags: available ? 1 : 0));
                if (available) continue;
#else
                if (usb.IsAvailable()) continue;
#endif
                UsbInterfaceLost();
                return;
            }
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
        catch (NetworkInformationException) { UsbInterfaceLost(); }
    }

    internal void UsbInterfaceLost()
    {
        lock (_gate)
        {
            if (_shutdown != null || _usb == null || _usbLost) return;
            _usbLost = true;
            const string reason = "USB connection ended. Connect the data cable and enable tethering again.";
            StopInput(reason, includeTiming: true, terminal: true);
            _message = reason;
            _stop.Cancel();
            _listener?.Stop();
            _ingress?.Stop();
            _udp?.Dispose();
        }
    }

    // Called under the session gate. The HostConnection has already retired
    // both input streams and established its neutral epoch. Do not reset an
    // acknowledgement that may have arrived before this supervision tick.
    private void WatchInput(Session s, long now)
    {
        if (s.Input.Armed)
        {
            var host = _output is OutputSlot slot ? slot.ExpirySource : _output as HostConnection;
            if (host != null && host.HasSourceExpiry &&
                host.TakeSourceExpiry(s.Id, s.Input.DeadlineUs) && s.Input.Clock.Valid(now))
            {
                if (s.Input.SuspendInput(now, "PC source lease expired"))
                {
                    Notify(s);
                    FreezeReceive(s.Input.Reason);
                }
                return;
            }
        }
        ExpireInput(s, now);
    }

    private async Task WatchLoop()
    {
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(10));
            while (await timer.WaitForNextTickAsync(_stop.Token))
            {
#if DB11
                using var measurement=Measure("watch");
#endif
                lock (_gate) { if (_active is { } s) WatchInput(s, MonoClock.Us); }
            }
        }
        catch (OperationCanceledException) { }
    }
    // Commit withdrawal before WPF waits on unrelated cleanup. CloseFromPcAsync
    // joins this same shutdown and retains the normal worker retirement checks.
    public void BeginCloseFromPc()
    {
        lock (_gate) _shutdown ??= ShutdownAsync(intentional: true);
    }

    public ValueTask CloseFromPcAsync() => StopAsync(intentional: true);
    public ValueTask DisposeAsync() => StopAsync(intentional: false);

    /// <summary>Revokes this listener generation without relinquishing controller ownership.</summary>
    public bool TryRetireLanBinding(bool onlyIdle, out Task retirement) =>
        TryRetireBinding(onlyIdle, out retirement, lanOnly: true);

    public bool TryRetireBinding(bool onlyIdle, out Task retirement, bool lanOnly = false)
    {
        lock (_gate)
        {
            retirement = Task.CompletedTask;
            if (lanOnly && _usb != null || onlyIdle && (_active != null || _bootstrap != null && MonoClock.Us < _pairUntil))
                return false;
            _bootstrap = null;
            _pairUntil = 0;
            retirement = WaitForShutdown(_shutdown ??= ShutdownAsync(intentional: true, bindingChanged: true));
            return true;
        }
    }

    private ValueTask StopAsync(bool intentional)
    {
        lock (_gate) return new(WaitForShutdown(_shutdown ??= ShutdownAsync(intentional)));
    }

    private static async Task WaitForShutdown(Task shutdown)
    {
        try { await shutdown.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); }
        catch (TimeoutException ex)
        { throw new IOException("Receiver workers are still stopping. Their resources remain owned until they exit.", ex); }
    }

    private async Task ShutdownAsync(bool intentional, bool bindingChanged = false)
    {
        // Called under the session gate. The existing TLS writer owns the terminal ACK.
        if (intentional && _active is { DisconnectRequested: false } s && !s.Input.Faulted)
        {
            s.ClosingOnPc = !bindingChanged;
            s.DisconnectRequested = true;
            StopInput(bindingChanged ? "PC network changed. Reconnect on the phone." :
                "Receiver closed on PC. Open it and tap Connect.", terminal: true);
            try { await s.ControlEnded.Task.WaitAsync(TimeSpan.FromMilliseconds(350)).ConfigureAwait(false); }
            catch (TimeoutException) { /* Peer unreachable. Retire local resources anyway. */ }
        }
        _stop.Cancel();
        _output.Disarm();
        _listener?.Stop();
        _ingress?.Stop();
        _udp?.Dispose();
        try
        {
            try { await Task.WhenAll(_tasks.Append(_ingress?.Completion ?? Task.CompletedTask)).ConfigureAwait(false); }
            finally
            {
                // The accept loop has exited. No new TLS clients can be added.
                Task[] clients;
                lock (_clients) clients = _clients.ToArray();
                await Task.WhenAll(clients).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
        catch (Exception ex)
        {
            lock (_gate) FreezeReceive($"Receiver worker exited during shutdown ({ex.GetType().Name})");
        }
        finally
        {
            _certificate.Dispose();
            _trust?.Detach(this, dispose: !_borrowedTrust);
            _slots.Dispose();
            _feedbackWake.Dispose();
            _stop.Dispose();
        }
    }
}
