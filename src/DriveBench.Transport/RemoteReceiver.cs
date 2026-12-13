using System.Buffers.Binary;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Net.Sockets;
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
    public bool UsesUsb { get; init; }
    public bool Resuming { get; init; }
    public bool WaitingForNeutralProof { get; init; }
    public bool ControlsInterrupted { get; init; }
    public bool PreviousPhoneEnded { get; init; }
    public bool DisconnectedOnPc { get; init; }
    public bool PairingAttemptFailed { get; init; }
}

public enum ReceiverIdentityHealth { Valid, ExpiringSoon, Expired }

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
    private sealed class Session(ConnectionPath path, IPAddress address)
    {
        public readonly CancellationTokenSource Stop = CancellationTokenSource.CreateLinkedTokenSource(path.Stop.Token);
        public readonly Admission Input = new();
        public readonly InputDiagnostics Diagnostics = new();
        public readonly SemaphoreSlim Changed = new(0,1);
        public bool Retired;
        public ulong Id = BinaryPrimitives.ReadUInt64LittleEndian(RandomNumberGenerator.GetBytes(8)) & 0x7fff_ffff_ffff_ffff;
        public readonly byte[] InKey = RandomNumberGenerator.GetBytes(32), OutKey = RandomNumberGenerator.GetBytes(32);
        public readonly ConnectionPath Path = path;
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
        public bool AutomaticControls;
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
    private readonly object _gate = new();
    private readonly IOutputOwner _output;
    private readonly CancellationTokenSource _stop = new();
    private readonly SemaphoreSlim _slots = new(2);
    private X509Certificate2 _certificate;
    private readonly Dictionary<X509Certificate2, int> _certificateUsers = new(ReferenceEqualityComparer.Instance);
    private readonly TrustedDeviceStore? _trust;
    private readonly AdmissionTrace? _admissionTrace;
    private bool _firstTraceAssigned;
    private volatile AdmissionTrace? _lanTrace, _usbTrace;
    public bool HasAdditionalAdmissionIncident => _lanTrace?.HasIncident == true || _usbTrace?.HasIncident == true;
    public void WriteAdditionalAdmissionTraces(System.IO.Compression.ZipArchive zip)
    {
        _lanTrace?.WriteZipEntries(zip, "admission-lan");
        _usbTrace?.WriteZipEntries(zip, "admission-usb");
    }
    private readonly Func<CancellationToken, Task>? _beforeFeedbackSend;
    private sealed class ConnectionPath(TcpListener listener, Socket udp, UsbReceiverBinding? usb, int interfaceIndex, bool nativeFeedback, CancellationToken shutdown)
    {
        public readonly TcpListener Listener = listener;
        public readonly Socket Udp = udp;
        public readonly SafeSocketHandle? FeedbackSocket = nativeFeedback ? udp.SafeHandle : null;
        public readonly UsbReceiverBinding? Usb = usb;
        public readonly int InterfaceIndex = interfaceIndex;
        public readonly IPEndPoint Control = (IPEndPoint)listener.LocalEndpoint;
        public readonly int InputPort = ((IPEndPoint)udp.LocalEndPoint!).Port;
        public readonly CancellationTokenSource Stop = CancellationTokenSource.CreateLinkedTokenSource(shutdown);
        public ReceiveWorker Ingress = null!;
        public AdmissionTrace? Trace;
        public Task[] Tasks = [];
        public readonly List<Task> Clients = [];
        public bool Retired;
        public Task? Drained;
    }
    private ConnectionPath? _lan, _wired;
    private bool _usbLost, _workersStarted;
    private Task _feedback = Task.CompletedTask, _watch = Task.CompletedTask;
    private Task? _shutdown;
    private ConnectionPath? PreferredPath => _lan is { Retired: false } lan ? lan : _wired is { Retired: false } wired ? wired : null;
    public bool UsbLost { get { lock (_gate) return _usbLost && PreferredPath == null; } }
    public string TransportReport
    {
        get { lock (_gate) return (_lan is { Retired: false } ? "Transport: Wi-Fi / LAN" : "Transport: no LAN listener") +
            (_wired is { Retired: false, Usb: { } usb } ? $"; USB tethering: {usb.AdapterName}; index={usb.Index}; local={usb.Address}/{usb.PrefixLength}" : ""); }
    }
    private long _retiredReceived, _retiredOverflow, _retiredInvalid;
    private long Received => _retiredReceived + (_lan?.Ingress.Received ?? 0) + (_wired?.Ingress.Received ?? 0);
    private long Overflow => _retiredOverflow + (_lan?.Ingress.Overflow ?? 0) + (_wired?.Ingress.Overflow ?? 0);
    private long Invalid => _retiredInvalid + (_lan?.Ingress.Invalid ?? 0) + (_wired?.Ingress.Invalid ?? 0);
    private string IngressReport() => (_lan?.Ingress.Report(), _wired?.Ingress.Report()) switch
    {
        ({ } lan, { } usb) => $"LAN: {lan}\nUSB: {usb}",
        ({ } lan, _) => lan,
        (_, { } usb) => usb,
        _ => "not started"
    };
    private readonly Queue<string> _receiveFaults = new();
    private long _faultNumber, _retiredSuspensions, _retiredRecoveries;
    internal string? LastHandshakeFailure { get; private set; }
    internal bool ControlClientsDrained => _slots.CurrentCount == 2;
    public long ReceiveFaultNumber => Interlocked.Read(ref _faultNumber);
    public void SaveCompactTiming()
    {
        if (!Latency.Compact) return;
        lock (_gate)
            Latency.Add(new(LatencyTrace.Stage.IngressTotals, 0, 0, null, Received, Overflow, Invalid,
                _retiredSuspensions, _retiredRecoveries));
        Latency.SaveCompact(TransportReport);
    }

#if DRIVEBENCH_SOAK_WINDOWS
    // Sampled by the engineering workload at interval boundaries only.
    internal (long Read, long Overflow, long Invalid, long Suspended, long Recovered) SoakCounters()
    {
        lock (_gate)
            return (Received, Overflow, Invalid,
                _retiredSuspensions + (_active?.Input.SuspensionCount ?? 0),
                _retiredRecoveries + (_active?.Input.RecoveryCount ?? 0));
    }
#endif

    public string ReceiveTimingReport
    {
        get { lock (_gate) return $"DriveBench Receiver{Version} receive timing — worker checkpoint, 150 ms watchdog\nLocal processing measurements, not radio-only. Times in microseconds. Maxima cover this receiver lifetime.\n" +
            TransportReport + "\n" + IngressReport() +
            $"\nCurrent session input sequence: accepted={_active?.AcceptedSequence ?? 0}, last submitted movement={_output.AppliedNetworkSequence}. Zero means no sequence recorded.\n" +
            $"Recovery lifetime: suspensions={_retiredSuspensions+(_active?.Input.SuspensionCount ?? 0)}, completed={_retiredRecoveries+(_active?.Input.RecoveryCount ?? 0)}; active-recovering={_active?.Input.Recovering ?? false}; window-us={Admission.RecoveryWindowUs}, policy={Admission.RecoveryPolicy}, source-hold-us={InputTiming.SourceHoldUs}\nGC collection counts: {GC.CollectionCount(0)}/{GC.CollectionCount(1)}/{GC.CollectionCount(2)} (counts do not identify a pause cause)\n" + string.Join("\n",_receiveFaults); }
    }
    private void FreezeReceive(string reason)
    {
        if(_receiveFaults.Count>=64) _receiveFaults.Dequeue();
        long now=MonoClock.Us;
        string state=_active is { } s ? $"session={s.Id} net-epoch={s.Input.Epoch} armed={s.Input.Armed} recovering={s.Input.Recovering} recovery-left-us={Math.Max(0,s.Input.RecoveryUntilUs-now)} completed={s.Input.RecoveryCount} drop={s.Input.LastRejection}; " : "no active session; ";
        _receiveFaults.Enqueue($"{DateTimeOffset.UtcNow:O} pc-us={now} reason={reason}; " + state + IngressReport());
        Interlocked.Increment(ref _faultNumber);
    }
    private void Retire(Session s)
    {
        if(s.Retired) return;
        int invalidated = s.FeedbackCadence.Invalidate(0, false);
        for (int i = 0; i < invalidated; i++) RecordScheduler(4, s.Id);
        s.Retired=true;_retiredSuspensions+=s.Input.SuspensionCount;_retiredRecoveries+=s.Input.RecoveryCount;
    }
    private static void Notify(Session s)
    {
        // A coalesced state-change notification, never a periodic input/lease renewal.
        try { s.Changed.Release(); } catch(SemaphoreFullException) { }
    }
    private volatile Session? _active;
    private string? _bootstrap, _credential;
    private long _pairUntil;
    private long _failedPairingInvitation;
    private bool _previousPhoneEnded, _disconnectedOnPc;
    private string? _message;
    public const int DefaultControlPort = 49174, DefaultInputPort = 49173;
    private ConnectionPath? _pairPath;
    public IPEndPoint? ListeningEndpoint => EndpointFor(false) ?? EndpointFor(true);
    public IPEndPoint? EndpointFor(bool usb)
    {
        lock (_gate)
            return _shutdown == null && (usb ? _wired : _lan) is { Retired: false } path ? path.Control : null;
    }
    public int ControlPort => ListeningEndpoint?.Port ?? 0;
    public int InputPort { get { lock (_gate) return PreferredPath?.InputPort ?? 0; } }
    public event Action? ConnectionPathLost;
    public bool? ActiveUsesUsb { get { lock (_gate) return _active is { } session ? session.Path.Usb != null : null; } }
    public string Fingerprint { get { lock (_gate) return Convert.ToHexString(_certificate.GetCertHash(HashAlgorithmName.SHA256)).ToLowerInvariant(); } }
    public DateTimeOffset IdentityExpires { get { lock (_gate) return _certificate.NotAfter.ToUniversalTime(); } }
    public ReceiverIdentityHealth IdentityHealth => IdentityHealthAt(DateTimeOffset.UtcNow);

    internal ReceiverIdentityHealth IdentityHealthAt(DateTimeOffset now)
    {
        var remaining = IdentityExpires - now;
        if (remaining <= TimeSpan.Zero) return ReceiverIdentityHealth.Expired;
        return remaining <= TimeSpan.FromDays(30) ? ReceiverIdentityHealth.ExpiringSoon : ReceiverIdentityHealth.Valid;
    }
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
        _output = output; _beforeFeedbackSend=beforeFeedbackSend; _trust = trust;
        _admissionTrace = admissionTrace;
        if (trust != null) { _certificate = trust.LoadCertificate(); return; }
        // Windows Schannel needs an OS-backed temporary user key; an EphemeralKeySet import cannot serve TLS there.
        byte[] pfx = TrustedDeviceStore.NewCertificate(DateTimeOffset.UtcNow);
        try { _certificate = X509CertificateLoader.LoadPkcs12(pfx, null,
            OperatingSystem.IsWindows() ? X509KeyStorageFlags.UserKeySet : X509KeyStorageFlags.EphemeralKeySet); }
        finally { CryptographicOperations.ZeroMemory(pfx); }
    }
    public bool RenewIdentity()
    {
        lock (_gate)
        {
            if (_active != null || _shutdown != null || _trust == null) return false;
            var replacement = _trust.RenewIdentity();
            var previous = _certificate;
            _certificate = replacement;
            _credential = _bootstrap = null;
            _pairUntil = 0;
            _message = "Pairing identity renewed. Scan a new QR on each phone.";
            if (!_certificateUsers.ContainsKey(previous)) previous.Dispose();
            return true;
        }
    }
    public TrustedDeviceStore.Phone[] TrustedPhones
    { get { lock (_gate) return _trust?.Phones ?? []; } }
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
    public void Start(IPAddress address, int controlPort = DefaultControlPort, int inputPort = DefaultInputPort, UsbReceiverBinding? usb = null)
    {
        AddPath(address, usb, controlPort, inputPort);
    }

    public void AddPath(IPAddress address, UsbReceiverBinding? usb = null,
        int controlPort = DefaultControlPort, int inputPort = DefaultInputPort, int interfaceIndex = 0)
    {
        lock (_gate)
        {
            if (_shutdown != null) throw new ObjectDisposedException(nameof(RemoteReceiver));
            if ((usb == null ? _lan : _wired) != null)
                throw new InvalidOperationException("The previous listener for this transport still owns its resources");
            if (PreferredPath?.Control.Address.Equals(address) == true)
                throw new IOException("Both transports report the same local address. Choose a different LAN adapter.");
            var listener = new TcpListener(address, controlPort);
            var udp = new Socket(address.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
            ConnectionPath? path = null;
            try
            {
                if (usb != null)
                {
                    if (!usb.Address.Equals(address) || usb.Index <= 0 || !usb.IsAvailable())
                        throw new IOException("The selected USB adapter is unavailable. Enable tethering and refresh the adapter list.");
                    usb.Configure(listener.Server);
                    usb.Configure(udp);
                }
                else if (interfaceIndex > 0)
                {
                    UsbReceiverBinding.ConfigureIpv4Interface(listener.Server, interfaceIndex);
                    UsbReceiverBinding.ConfigureIpv4Interface(udp, interfaceIndex);
                }
                // Specific-address binding and exclusive Windows ownership prevent socket sharing.
                if (OperatingSystem.IsWindows()) listener.ExclusiveAddressUse = udp.ExclusiveAddressUse = true;
                listener.Start(2);
                udp.ReceiveBufferSize = 16_384;
                udp.Bind(new IPEndPoint(address, inputPort));
                if (_dedicatedFeedback && !OperatingSystem.IsWindows()) udp.SendTimeout = 50;
                path = new ConnectionPath(listener, udp, usb, interfaceIndex,
                    _dedicatedFeedback && OperatingSystem.IsWindows(), _stop.Token);
                var bound = path;
                if (_admissionTrace != null)
                {
                    if (!_firstTraceAssigned) { bound.Trace = _admissionTrace; _firstTraceAssigned = true; }
                    else if (usb == null) bound.Trace = _lanTrace = new AdmissionTrace();
                    else bound.Trace = _usbTrace = new AdmissionTrace();
                }
                bound.Ingress = new ReceiveWorker(udp, (bytes, peer, received) => ProcessDatagram(bound, bytes, peer, received),
                    reason => IngressFailed(bound, reason), bound.Trace, Latency);
                if (usb == null) _lan = bound;
                else { _wired = bound; _usbLost = false; }
                bound.Ingress.Start();
                bound.Tasks = usb == null
                    ? [Task.Run(() => AcceptLoop(bound))]
                    : [Task.Run(() => AcceptLoop(bound)), _trust == null ? Task.CompletedTask : Task.Run(() => UsbEndpointDiscovery.Listen(usb, bound.Control.Port,
                            (device, nonce, endpoint) => SignUsbEndpoint(bound, device, nonce, endpoint),
                            error => RecordConnectionEvent("usb-discovery", error), bound.Stop.Token))];
                if (!_workersStarted)
                {
                    _feedback = _dedicatedFeedback
                        ? Task.Factory.StartNew(FeedbackLoop, CancellationToken.None, TaskCreationOptions.LongRunning,
                            TaskScheduler.Default).Unwrap()
                        : Task.Run(FeedbackLoop);
                    _watch = Task.Run(WatchLoop);
                    _workersStarted = true;
                }
            }
            catch
            {
                if (path?.Ingress != null) _ = RetirePath(path, "Listener did not start");
                else { path?.Stop.Dispose(); listener.Stop(); udp.Dispose(); }
                throw;
            }
        }
    }

    public async Task RemovePathAsync(bool usb)
    {
        Task? drained;
        lock (_gate)
            drained = (usb ? _wired : _lan) is { } path ? RetirePath(path, "Selected network connection ended") : null;
        if (drained != null) await drained.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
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
    private string? SignUsbEndpoint(ConnectionPath path, string device, string nonce, string endpoint)
    {
        lock (_gate)
            return _shutdown == null && !path.Retired && !_stop.IsCancellationRequested &&
                IdentityHealth != ReceiverIdentityHealth.Expired
                ? _trust?.SignUsbEndpoint(device, nonce, Fingerprint, endpoint) : null;
    }

    public (string Text, long ExpiresUs)? OpenPairing(IPAddress address) => OpenPairing(address, null);

    public (string Text, long ExpiresUs)? OpenPairing(IPAddress address, IPAddress? advertisedAddress)
    {
        lock (_gate)
        {
            var path = PathAt(address);
            if (path == null || _stop.IsCancellationRequested || _active != null ||
                IdentityHealth == ReceiverIdentityHealth.Expired) return null;
            _output.Disarm();
            _credential = null;
            _pairPath = path;
            _bootstrap = Wire.Token(); _pairUntil = Math.Max(_pairUntil + 1, MonoClock.Us + 60_000_000);
            _failedPairingInvitation = 0;
            _message = "Scan this QR in DriveBench within 60 seconds";
            string link = path.Usb == null ? "" : "&link=usb";
            address = advertisedAddress ?? address;
            string host = address.IsIPv6LinkLocal ? new IPAddress(address.GetAddressBytes()).ToString() : address.ToString();
            return ($"drivebench://pair?v=1&host={host}&port={path.Control.Port}&pin={Fingerprint}&token={_bootstrap}{link}", _pairUntil);
        }
    }
    private ConnectionPath? PathAt(IPAddress address)
    {
        if (_lan is { Retired: false } lan && (lan.Control.Address.Equals(address) ||
            lan.Control.Address.Equals(IPAddress.Any) || lan.Control.Address.Equals(IPAddress.IPv6Any))) return lan;
        return _wired is { Retired: false } usb && usb.Control.Address.Equals(address) ? usb : null;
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
        lock (_gate)
        {
            if (timingDetail != null) FreezeReceive($"{reason} ({timingDetail})");
            if (_active is { } s)
            {
                // A late output callback must not erase an earlier, more specific input fault.
                if (!s.Input.Faulted)
                {
                    if(timingDetail == null && (includeTiming || s.Input.Armed)) FreezeReceive(reason);
                    s.Input.Disarm(includeTiming ? s.Diagnostics.Explain(reason, MonoClock.Us) : reason, terminal);
                    Notify(s);
                }
            }
            _output.Disarm(); _message = reason;
        }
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
            else StopInput(reason, includeTiming: true, timingDetail: timingDetail, terminal: true);
        }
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

    // The Host reports the source deadline it actually expired. A late callback cannot cancel newer input.
    public void OutputSourceExpired(long expiredDeadlineUs) => OutputSourceExpired(expiredDeadlineUs, null);
    public void OutputSourceExpired(long expiredDeadlineUs, IOutputOwner? owner)
    {
        lock (_gate)
        {
            if (owner != null && !AcceptOutputEvent(owner, "lease expiry")) return;
            if (_active is not { } s || !s.Input.Armed || expiredDeadlineUs<=0 ||
                s.Input.DeadlineUs>expiredDeadlineUs) return;
            if(s.Input.SuspendInput(MonoClock.Us,"PC source lease expired"))
            {
                FreezeReceive(s.Input.Reason);_output.Disarm();Notify(s);
            }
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
            else if (_active != null) StopInput("PC controller output interrupted", includeTiming: true, terminal: true);
            detach(); // Output becomes unavailable before any concurrent arm can be accepted.
            return true;
        }
    }
    private void ClearWaitingOutputProof(Session session)
    {
        // A released phone can keep its network epoch. The replacement has its own Host epoch,
        // and Arm still needs a new admitted neutral packet and a completed neutral Host report.
        session.Input.InvalidateNeutral(MonoClock.Us);
        session.FeedbackGeneration++;
        int invalidated = session.FeedbackCadence.Invalidate(0, false);
        for (int i = 0; i < invalidated; i++) RecordScheduler(4, session.Id);
        Notify(session);
    }

    public void InstallOutput(IOutputOwner owner)
    {
        lock (_gate)
        {
            if (_stop.IsCancellationRequested) throw new OperationCanceledException();
            if (_output is not OutputSlot slot) throw new InvalidOperationException("Receiver output is not replaceable.");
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
                AcceptedSequence = s.AcceptedSequence, PhoneName = s.WelcomeSent ? s.PhoneName : null, Authenticating = !s.WelcomeSent, UsesUsb = s.Path.Usb != null,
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
        if (!output.Ready || (!session.Input.Armed && !output.CanArm)) return output.Reason;
        if (!sync) return "Synchronizing clocks with the phone";
        return session.Input.Reason;
    }
    private async Task AcceptLoop(ConnectionPath path)
    {
        try
        {
            while (!path.Stop.IsCancellationRequested)
            {
                var client = await path.Listener.AcceptTcpClientAsync(path.Stop.Token);
                if (!_slots.Wait(0))
                {
                    client.Dispose();
                    continue;
                }
                Task task = Task.Run(async () =>
                {
                    try { await Serve(path, client); }
                    finally
                    {
                        try { client.Dispose(); }
                        finally { _slots.Release(); }
                    }
                });
                lock (path.Clients) { path.Clients.RemoveAll(t => t.IsCompleted); path.Clients.Add(task); }
                await Task.Delay(100, path.Stop.Token); // cap unauthenticated TLS work, independently of UDP
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or SocketException or ObjectDisposedException)
        {
            if (!path.Stop.IsCancellationRequested)
            {
                RecordConnectionEvent("listener-accept", ex);
                PathFailed(path, "Control listener stopped; check the network connection");
            }
        }
    }
    private async Task Serve(ConnectionPath path, TcpClient client)
    {
        Session? session = null;
        X509Certificate2? serverCertificate = null;
        Task usbWatch = Task.CompletedTask;
        string endReason = "retired";
        int controlStage = 1;
        long invitationAttempt = 0;
        FlightRecording.Record(FlightKind.CONTROL, MonoClock.Us, a: controlStage, reason: FlightReason.START);
        try
        {
            client.NoDelay = true;
            var address = ((IPEndPoint)client.Client.RemoteEndPoint!).Address;
            if (path.Usb is { } usb)
            {
                if (!usb.Allows(address)) return;
                usb.Configure(client.Client);
            }
            else if (path.InterfaceIndex > 0) UsbReceiverBinding.ConfigureIpv4Interface(client.Client, path.InterfaceIndex);
            lock (_gate)
            {
                if (path.Stop.IsCancellationRequested || IdentityHealth == ReceiverIdentityHealth.Expired) return;
                // Schannel uses the Receiver's OS-backed key. Retain the original key until
                // each TLS worker exits, including a pending exchange during renewal.
                serverCertificate = _certificate;
                _certificateUsers[serverCertificate] = _certificateUsers.GetValueOrDefault(serverCertificate) + 1;
            }
            using var tls = new SslStream(client.GetStream(), false);
            using var auth = CancellationTokenSource.CreateLinkedTokenSource(path.Stop.Token); auth.CancelAfter(TimeSpan.FromSeconds(30));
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
            var link = hello.TryGetProperty("link", out var transport) && transport.ValueKind != JsonValueKind.Null
                ? transport.ValueKind == JsonValueKind.String ? transport.GetString() : "invalid" : null;
            bool transportMatches = path.Usb != null ? link == "usb" : link is null or "" or "wifi";
            if (!transportMatches)
            {
                await ControlFraming.WriteAsync(tls, new { type = "error", code = "transport",
                    reason = "The selected connection does not match this Receiver endpoint" }, auth.Token);
                return;
            }
            bool buttons = hello.TryGetProperty("gameButton", out var buttonVersion) &&
                buttonVersion.ValueKind == JsonValueKind.Number && buttonVersion.TryGetInt32(out int version) && version == 2;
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
                await ControlFraming.WriteAsync(tls, new { type = "challenge", auth = 2, nonce, link = path.Usb != null ? "usb" : "wifi" }, auth.Token);
                var response = await controlReader.ReadAsync(tls, auth.Token);
                if (response.GetProperty("type").GetString() != "proof") throw new InvalidDataException("Invalid reconnect proof");
                proof = response.GetProperty("proof").GetString() ?? "";
            }
            string credential;
            lock (_gate)
            {
                auth.Token.ThrowIfCancellationRequested();
                if (_shutdown != null || path.Retired) return;
                if (!ReferenceEquals(serverCertificate, _certificate) || IdentityHealth == ReceiverIdentityHealth.Expired)
                    throw new InvalidDataException("Receiver pairing identity changed or expired");
                if (_active != null)
                {
                    if (resume && Wire.EqualToken(presented, _credential))
                        FreezeReceive("Reconnect deferred while the previous control session is still active");
                    throw new InvalidDataException("Receiver already has a phone");
                }
                bool valid = resume
                    ? persistent ? _trust!.Verify(deviceId, nonce, Fingerprint, proof) : Wire.EqualToken(presented, _credential)
                    : ReferenceEquals(_pairPath, path) && MonoClock.Us < _pairUntil && Wire.EqualToken(presented, _bootstrap);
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
                session = new Session(path, address) { PhoneName = string.IsNullOrWhiteSpace(phoneName) ? null : TrustedDeviceStore.FriendlyName(phoneName), ButtonProtocol = buttons, AutomaticControls = automatic, PostureProtocol = posture, Resuming = resume }; session.Input.RecoveryEnabled = true; if (session.Id == 0) session.Id = 1;
                _active = session; _output.Disarm();
                FreezeReceive((resume ? "Phone reconnected" : "Phone paired") + (path.Usb == null ? "" : " over USB"));
                FlightRecording.Record(FlightKind.SESSION, MonoClock.Us, session.Id, session.Input.Epoch,
                    flags: resume ? 1 : 0, reason: FlightReason.START);
            }
            if (path.Usb is { } binding)
            {
                var sessionStop = session.Stop.Token;
                usbWatch = Task.Run(() => WatchUsb(path, binding, sessionStop));
            }
            controlStage = 3;
            await ControlFraming.WriteAsync(tls, new { type = "welcome", v = 1, session = session.Id, inputPort = path.InputPort,
                inputKey = Convert.ToBase64String(session.InKey), statusKey = Convert.ToBase64String(session.OutKey), credential,
                auth = persistent ? 2 : 1, device = deviceId,
                receiverVersion = Version, link = path.Usb != null ? "usb" : "wifi", recovery = 4, sourceHoldUs = InputTiming.SourceHoldUs, recoveryWindowUs = Admission.RecoveryWindowUs, recoveryPolicy = Admission.RecoveryPolicy, inputBytes = buttons ? InputPacket.ButtonSize : InputPacket.Size, gameButton = buttons ? 2 : 0, automaticControls = automatic ? 1 : 0, posture = posture ? 1 : 0, statusBytes = 80, inputHz = 60, uiMaxUs = 50_000, sensorMaxUs = 50_000 }, auth.Token);
            lock (_gate) session.WelcomeSent = true;
            using var controlWriter = new ControlFraming.EstablishedWriter();
            while (!session.Stop.IsCancellationRequested)
            {
                using var step = CancellationTokenSource.CreateLinkedTokenSource(session.Stop.Token); step.CancelAfter(TimeSpan.FromSeconds(2));
                long pc1 = MonoClock.Us;
                await controlWriter.WriteAsync(tls, new { type = "tick", pc1 }, step.Token);
                controlStage = 4;
                var reply = await controlReader.ReadAsync(tls, step.Token); long pc4 = MonoClock.Us;
                var commandValue = reply.GetProperty("command");
                string command = commandValue.ValueKind == JsonValueKind.String && commandValue.ValueEquals("none"u8)
                    ? "none" : commandValue.GetString() ?? "none";
                long id = reply.GetProperty("request").GetInt64();
                object ack;
                bool terminal;
                lock (_gate)
                {
                    if (!ReferenceEquals(_active, session)) break;
                    session.Input.Clock.Observe(pc1, reply.GetProperty("phone2").GetInt64(), reply.GetProperty("phone3").GetInt64(), pc4);
                    session.Samples++;
                    ExpireInput(session, MonoClock.Us);
                    if (id > session.LastCommand && !session.DisconnectRequested &&
                        !(session.AutomaticControls && session.Input.Faulted))
                    {
                        session.LastCommand = id;
                        if (command == "stop") { if(session.Input.Armed) FreezeReceive("Phone requested neutral output over TLS"); session.Input.Disarm("Controls released"); _output.Disarm(); }
                        else if (session.PostureProtocol && command == "posture-stop")
                        {
                            if (!reply.TryGetProperty("epoch", out var expected) || !expected.TryGetUInt32(out uint epoch) ||
                                !session.Input.SuspendPosture(epoch, MonoClock.Us, _output.Ready))
                                session.Input.Disarm("Posture suspension unavailable; controls released");
                            _output.Disarm();
                        }
                        else if (session.PostureProtocol && command == "posture-arm")
                        {
                            if (session.Samples >= 8 && reply.TryGetProperty("epoch", out var expected) &&
                                expected.TryGetUInt32(out uint epoch) && session.Input.ReacquirePosture(epoch, MonoClock.Us, _output.CanArm))
                                session.Diagnostics.ResetRejection();
                        }
                        else if (command == "suspend")
                        {
                            if(session.Input.Armed && session.Input.SuspendInput(MonoClock.Us,"Phone requested temporary neutral")) _output.Disarm();
                        }
                        else if (command == "arm" && session.Samples >= 8)
                        {
                            bool expectedEpoch = !session.AutomaticControls ||
                                (reply.TryGetProperty("epoch", out var requested) && requested.TryGetUInt32(out uint epoch) && epoch == session.Input.Epoch);
                            if (expectedEpoch && session.Input.Arm(reply.GetProperty("gyro").GetBoolean(), MonoClock.Us, _output.CanArm))
                                session.Diagnostics.ResetRejection();
                        }
                        else if (command != "none" && command != "arm") throw new InvalidDataException("Unsupported command");
                    }
                    terminal = session.DisconnectRequested || session.AutomaticControls && session.Input.Faulted;
                    bool sync = session.Samples >= 8 && session.Input.Clock.Valid(pc4);
                    var availability = _output.Availability;
                    while(session.Changed.Wait(0)) { } // This ACK includes all transitions observed under the gate.
                    FlightRecording.Record(FlightKind.CONTROL, MonoClock.Us, session.Id, session.Input.Epoch,
                        a: id, b: pc4 - pc1, c: session.Input.RecoveryCount, d: session.LastCommand,
                        flags: (session.Input.Armed ? 1 : 0) | (session.Input.Recovering ? 2 : 0) |
                            (sync ? 4 : 0) | (availability.Ready ? 8 : 0),
                        reason: command switch { "arm" => FlightReason.ARM, "stop" => FlightReason.STOP,
                            "suspend" => FlightReason.SUSPEND, _ => FlightReason.NONE });
                    ack = new { type = "ack", epoch = session.Input.Epoch, armed = session.Input.Armed, recovering = session.Input.Recovering, recoveries = session.Input.RecoveryCount, postureSuspended = session.Input.PostureSuspended,
                        sync, ready = availability.Ready && (session.Input.Armed || availability.CanArm), real = _output.Status.RealDriver, command = session.LastCommand,
                        terminal, closeCause = session.ClosingOnPc ? "receiverClosing" : null, reason = ConnectionReason(session, sync, availability) };
                }
                controlStage = 5;
                await controlWriter.WriteAsync(tls, ack, step.Token);
                if (terminal) break;
                await session.Changed.WaitAsync(TimeSpan.FromMilliseconds(session.Samples < 8 ? 5 : 100),session.Stop.Token);
            }
        }
        catch (Exception ex) when (ex is IOException or SocketException or AuthenticationException or OperationCanceledException or InvalidDataException or JsonException or KeyNotFoundException or InvalidOperationException or TimeoutException or FormatException or CryptographicException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            endReason = ex.GetType().Name;
            if (controlStage <= 3 && !path.Stop.IsCancellationRequested)
            {
                string detail = ex is InvalidDataException ? $": {ex.Message}" : "";
                lock (_gate)
                {
                    if (_pairUntil != 0 && _pairUntil == invitationAttempt && _active == null)
                        _failedPairingInvitation = invitationAttempt;
                    LastHandshakeFailure = $"Control stage {controlStage}: {endReason}{detail}";
                    FreezeReceive(LastHandshakeFailure);
                }
            }
            bool intentional = path.Stop.IsCancellationRequested || session?.Stop.IsCancellationRequested == true;
            if (!intentional && controlStage < 4) RecordConnectionEvent($"control-{controlStage}", ex);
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
                if (serverCertificate != null)
                {
                    if (_certificateUsers[serverCertificate] == 1)
                    {
                        _certificateUsers.Remove(serverCertificate);
                        if (!ReferenceEquals(serverCertificate, _certificate)) serverCertificate.Dispose();
                    }
                    else _certificateUsers[serverCertificate]--;
                }
                if (session != null && ReferenceEquals(_active, session))
                {
                    if (session.WelcomeSent)
                    {
                        _previousPhoneEnded = true;
                        _disconnectedOnPc = session.DisconnectedOnPc;
                    }
                    FreezeReceive("Phone control session ended (" + endReason + ")");
                    FlightRecording.Record(FlightKind.SESSION, MonoClock.Us, session.Id, session.Input.Epoch, reason: FlightReason.END);
                    Retire(session); _active = null; _output.Disarm(); _message = "Phone disconnected · Reconnect on the phone";
                }
            }
            if (session != null)
            {
                session.ControlEnded.TrySetResult();
                session.Stop.Cancel();
                try { await usbWatch.ConfigureAwait(false); }
                finally
                {
                    session.Stop.Dispose();
                    session.Changed.Dispose();
                    CryptographicOperations.ZeroMemory(session.InKey);
                    CryptographicOperations.ZeroMemory(session.OutKey);
                }
            }
        }
    }
    private void ProcessDatagram(ConnectionPath path, byte[] buffer, DatagramSource endpoint, long receivedUs)
    {
        // Keep inactive-listener traffic outside the active session's admission gate.
        if (!ReferenceEquals(_active?.Path, path)) return;
        bool wakeFeedback = false;
        long waiting = MonoClock.Us, entered=waiting, decoded=waiting, admitted=waiting, published=waiting;
        path.Trace?.ProcessEntered(waiting);
        path.Ingress.Stage("gate");
        lock (_gate)
        {
            entered = MonoClock.Us; decoded=admitted=published=entered;
            var s = _active;
            path.Ingress.Stage("auth");
            if (s != null && ReferenceEquals(s.Path, path) && !path.Retired && !s.DisconnectRequested && !(s.AutomaticControls && s.Input.Faulted) &&
                (endpoint with { Port = 0 }) == s.PeerAddress &&
                (s.Endpoint == null || s.Endpoint.Value.Port == endpoint.Port) && InputPacket.TryDecode(buffer, s.InKey, out var packet) && packet.ButtonProtocol == s.ButtonProtocol && (!packet.PostureProof || s.PostureProtocol))
            {
                decoded = MonoClock.Us;
                path.Ingress.Stage("admission");
                // Original source timestamps govern freshness. Ingress time is diagnostic only.
                long now = MonoClock.Us;
                uint before = s.Input.Epoch; bool wasArmed = s.Input.Armed, wasRecovering = s.Input.Recovering;
                bool firstPostureProof = packet.PostureProof && !s.Input.HasPostureProof;
                bool accepted = s.Input.Accept(packet, s.Id, now, out long deadline, _output.CanArm);
                admitted = MonoClock.Us;
                if (accepted && firstPostureProof) Notify(s);
                FlightRecording.Record(FlightKind.INPUT_ARRIVAL, receivedUs, s.Id, packet.Epoch, packet.Sequence,
                    a: packet.SentUs, b: packet.SampleUs, c: packet.UiAgeUs, d: packet.SensorAgeUs, flags: packet.Flags);
                FlightRecording.Record(FlightKind.INPUT_ADMISSION, admitted, s.Id, s.Input.Epoch, packet.Sequence,
                    a: waiting - receivedUs, b: entered - waiting, c: decoded - entered, d: admitted - decoded,
                    flags: RejectionCode(s.Input.LastRejection),
                    reason: accepted ? FlightReason.ACCEPTED : FlightReason.REJECTED,
                    incident: admitted - receivedUs > 25_000);
                if (before != s.Input.Epoch)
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
                    _output.Disarm();Notify(s);
                }
                if(!wasArmed && s.Input.Armed) {
                    if (Latency.Compact)
                        Latency.Add(new(LatencyTrace.Stage.SafetyEvent, s.Id, packet.Sequence, null, admitted, Flags: 5));
                    FlightRecording.Record(FlightKind.RECOVERY, admitted, s.Id, s.Input.Epoch, packet.Sequence,
                        reason: FlightReason.RECOVERED);
                    FreezeReceive("Automatically recovered from fresh input");Notify(s);
                }
                s.Diagnostics.Observe(now,accepted,s.Input.LastRejection);
                path.Ingress.Stage("output");
                bool tracePacket = packet.Session == s.Id && Latency.HasRoom;
                if (accepted)
                {
                    s.AcceptedSequence = packet.Sequence;
                    if (s.Endpoint == null && !packet.Armed && packet.Neutral) s.PinEndpoint(endpoint.Port);
                    if (s.Endpoint != null && packet.Armed && s.Input.Armed)
                    {
                        if (Latency.Compact) _output.Publish(packet.Report, deadline, packet.Sequence, s.Id, admitted);
                        else _output.Publish(packet.Report, deadline, packet.Sequence, s.Id);
                    }
                    published = MonoClock.Us;
                }
                if (s.ButtonProtocol && packet.Session == s.Id && packet.Epoch == s.Input.Epoch)
                {
                    // A fresh foreground tap while idle never needs a gyro sample or a driving lease.
                    bool idleProof = !s.Input.PostureSuspended && !packet.PostureProof && !s.Input.Armed && !packet.Armed && packet.Neutral &&
                        (packet.Flags & 2) != 0 && packet.UiAgeUs <= 50_000 &&
                        now >= receivedUs && now - receivedUs < 40_000;
                    bool ready = packet.GameTapUs > 0 && s.Samples >= 8 && before == s.Input.Epoch && !wasRecovering && !s.Input.Recovering &&
                        !s.Input.Faulted && (s.Input.Armed ? accepted && _output.Ready : idleProof && _output.CanArm);
                    switch (s.GameButton.Observe(packet, s.Input.Clock, now, ready, out long gameButtonDeadline))
                    {
                        case GameButtonCommand.Pulse:
                            s.PinEndpoint(endpoint.Port);
                            _output.PulseGameButton(gameButtonDeadline);
                            break;
                        case GameButtonCommand.Cancel:
                            _output.CancelGameButton();
                            break;
                    }
                }
                if (tracePacket)
                {
                    long lower = 0, upper = 0;
                    bool offsetValid = !Latency.Compact && s.Input.Clock.TryGetDiagnosticOffset(admitted, out lower, out upper);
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
        path.Ingress.Stages(entered-waiting, decoded-entered, admitted-decoded, published-admitted);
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
        using var native = _dedicatedFeedback && OperatingSystem.IsWindows() ? new NativeFeedbackSend() : null;
        var key = new byte[32];
        var bytes = new byte[Wire.StatusSize]; // The feedback worker owns it until the send completes or drains.
        Latency.RecordFeedbackCadence(FeedbackCadence.StatusIntervalUs, FeedbackCadence.NeutralIntervalUs);
        using var preciseWait = _dedicatedFeedback ? new FeedbackDeadlineWait(_feedbackWake, stop, FeedbackNow) : null;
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
                        native.Send(session.Path.FeedbackSocket!, bytes, destination, token);
                    else if (_dedicatedFeedback)
                        session.Path.Udp.SendTo(bytes, SocketFlags.None, destination);
                    else
                        await session.Path.Udp.SendToAsync(bytes, SocketFlags.None, destination, token).ConfigureAwait(false);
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
                catch (ObjectDisposedException) when (stop.IsCancellationRequested || token.IsCancellationRequested) { }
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
    private void ExpireInput(Session s,long now)
    {
        if(!s.Input.Expire(now)) return;
        FlightRecording.Record(FlightKind.RECOVERY, now, s.Id, s.Input.Epoch, reason: FlightReason.EXPIRED, incident: true);
        FreezeReceive(s.Input.Reason);
        s.Input.AnnotateInterruption(s.Diagnostics.Explain(s.Input.Reason,now));
        _output.Disarm();Notify(s);
    }
    private async Task WatchUsb(ConnectionPath path, UsbReceiverBinding usb, CancellationToken stop)
    {
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(500));
            while (await timer.WaitForNextTickAsync(stop))
            {
                if (usb.IsAvailable()) continue;
                PathFailed(path, "USB connection ended. Connect the data cable and enable tethering again.");
                return;
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (NetworkInformationException) { PathFailed(path, "USB adapter is unavailable"); }
    }

    internal void UsbInterfaceLost()
    {
        ConnectionPath? path;
        lock (_gate) path = _wired;
        if (path != null) PathFailed(path, "USB connection ended. Connect the data cable and enable tethering again.");
    }

    private void IngressFailed(ConnectionPath path, string reason)
    {
        lock (_gate)
            if (!path.Retired && ReferenceEquals(_active?.Path, path))
                StopInput(reason, includeTiming: true, terminal: true);
    }

    private void PathFailed(ConnectionPath path, string reason)
    {
        lock (_gate)
        {
            if (_shutdown != null || path.Retired) return;
            _ = RetirePath(path, reason);
        }
        ConnectionPathLost?.Invoke();
    }

    // Under _gate: revoke this path's output authority before closing any of its sockets.
    private Task RetirePath(ConnectionPath path, string reason)
    {
        if (path.Drained != null) return path.Drained;
        path.Retired = true;
        if (path.Usb != null) _usbLost = true;
        if (ReferenceEquals(_pairPath, path)) { _pairPath = null; _bootstrap = null; _pairUntil = 0; }
        if (ReferenceEquals(_active?.Path, path))
        {
            StopInput(reason, includeTiming: true, terminal: true);
            _message = reason;
        }
        path.Stop.Cancel();
        path.Listener.Stop();
        path.Ingress.Stop();
        path.Udp.Dispose();
        return path.Drained = Task.Run(() => DrainPath(path));
    }

    private async Task DrainPath(ConnectionPath path)
    {
        try
        {
            try { await Task.WhenAll(path.Tasks.Append(path.Ingress.Completion)).ConfigureAwait(false); }
            finally
            {
                Task[] clients;
                lock (path.Clients) clients = path.Clients.ToArray();
                await Task.WhenAll(clients).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (path.Stop.IsCancellationRequested) { }
        catch (Exception ex)
        {
            lock (_gate) FreezeReceive($"Receiver path worker exited ({ex.GetType().Name})");
        }
        finally
        {
            lock (_gate)
            {
                _retiredReceived += path.Ingress.Received;
                _retiredOverflow += path.Ingress.Overflow;
                _retiredInvalid += path.Ingress.Invalid;
                if (ReferenceEquals(_lan, path)) _lan = null;
                if (ReferenceEquals(_wired, path)) _wired = null;
            }
            path.Stop.Dispose();
        }
    }

    private async Task WatchLoop()
    {
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(10));
            while (await timer.WaitForNextTickAsync(_stop.Token))
                lock (_gate) { if (_active is { } s) ExpireInput(s, MonoClock.Us); }
        }
        catch (OperationCanceledException) { }
    }
    public ValueTask CloseFromPcAsync() => StopAsync(intentional: true);
    public ValueTask DisposeAsync() => StopAsync(intentional: false);

    private async ValueTask StopAsync(bool intentional)
    {
        Task shutdown;
        lock (_gate) shutdown = _shutdown ??= ShutdownAsync(intentional);
        try { await shutdown.WaitAsync(TimeSpan.FromSeconds(2)); }
        catch (TimeoutException ex)
        { throw new IOException("Receiver workers are still stopping. Their resources remain owned until they exit.", ex); }
    }

    private async Task ShutdownAsync(bool intentional)
    {
        // Called under the session gate. Reject new inputs immediately. The
        // existing TLS writer owns framing, including the final terminal ACK.
        if (intentional && _active is { DisconnectRequested: false } s && !s.Input.Faulted)
        {
            s.ClosingOnPc = true;
            s.DisconnectRequested = true;
            StopInput("Receiver closed on PC. Open it and tap Connect.", terminal: true);
            try { await s.ControlEnded.Task.WaitAsync(TimeSpan.FromMilliseconds(350)).ConfigureAwait(false); }
            catch (TimeoutException) { /* Peer unreachable. Retire local resources anyway. */ }
        }
        Task lan, wired;
        lock (_gate)
        {
            _stop.Cancel();
            _output.Disarm();
            lan = _lan is { } local ? RetirePath(local, "Receiver stopped") : Task.CompletedTask;
            wired = _wired is { } usb ? RetirePath(usb, "Receiver stopped") : Task.CompletedTask;
        }
        try
        {
            await Task.WhenAll(lan, wired, _feedback, _watch).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
        catch (Exception ex)
        {
            lock (_gate) FreezeReceive($"Receiver worker exited during shutdown ({ex.GetType().Name})");
        }
        finally
        {
            _certificate.Dispose();
            _trust?.Dispose();
            _slots.Dispose();
            _feedbackWake.Dispose();
            _stop.Dispose();
        }
    }
}
