using DriveBench.Core;
using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;

namespace DriveBench.Transport;

// One producer and one consumer. The producer never takes an application lock or runs validation.
internal sealed class ReceiveWorker
{
    internal const int Capacity = 16;
    // One producer scratch slot beyond the 16 publishable entries. Even at
    // capacity head cannot alias a queued slot. A drop leaves head unchanged.
    private const int Storage = Capacity + 1;
    private sealed class Slot
    {
        internal readonly byte[] Bytes = new byte[256];
        internal int Length;
        internal DatagramSource Endpoint;
        internal long ReceivedUs;
    }
    private readonly Slot[] _ring = Enumerable.Range(0, Storage).Select(_ => new Slot()).ToArray();
    private readonly Socket _socket;
    private readonly Action<byte[], DatagramSource, long> _process;
    private readonly Action<Exception> _failed;
    private readonly AdmissionTrace? _trace;
    private readonly LatencyTrace? _latency;
    private readonly AutoResetEvent _available = new(false);
    private readonly TaskCompletionSource _done = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Thread? _reader, _consumer;
    private long _head, _tail, _received, _overflow, _invalid, _peerResets, _maxQueueUs, _maxWorkUs, _lastReceiveUs;
    private long _gateUs, _decodeUs, _admitUs, _outputUs, _stageAt;
    private string _stage = "idle";
    private int _running = 1, _remaining = 2;
    private Exception? _failure;
    internal ReceiveWorker(Socket socket, Action<byte[], DatagramSource, long> process, Action<Exception> failed,
        AdmissionTrace? trace = null, LatencyTrace? latency = null)
    { _socket = socket; _process = process; _failed = failed; _trace = trace; _latency = latency; }
    internal Action? AfterWorkerCleanupForTest { get; set; }
    internal Task Completion => _done.Task;
    internal long Received => Interlocked.Read(ref _received);
    internal long Overflow => Interlocked.Read(ref _overflow);
    internal long Invalid => Interlocked.Read(ref _invalid);
    internal bool ReaderAlive => _reader?.IsAlive == true;
    internal bool ConsumerAlive => _consumer?.IsAlive == true;
    internal void Start()
    {
        _reader = new Thread(Read) { IsBackground = true, Name = "DriveBench UDP ingress" };
        _consumer = new Thread(Process) { IsBackground = true, Name = "DriveBench UDP admission" };
        // Modest per-thread request; no process-wide/realtime priority or busy spinning.
        try { _reader.Priority = ThreadPriority.AboveNormal; } catch (Exception ex) when (ex is PlatformNotSupportedException or System.Security.SecurityException) { }
        bool consumerStarted = false;
        try
        {
            _consumer.Start();
            consumerStarted = true;
            _reader.Start();
        }
        catch
        {
            _reader = null;
            if (!consumerStarted) _consumer = null;
            Stop();
            if (!consumerStarted) Finished();
            Finished(); // No reader will signal completion.
            throw;
        }
    }
    internal void Stop()
    {
        Interlocked.Exchange(ref _running, 0);
        _socket.Dispose(); // Unblocks the synchronous receive on Windows and Linux.
        try { _available.Set(); } catch (ObjectDisposedException) { }
    }
    // Only Process and its synchronous callback publish these six maxima
    // and the current stage. Capture may read them concurrently.
    private static void Max(ref long target, long value)
    {
        if (value > Volatile.Read(ref target)) Volatile.Write(ref target, value);
    }
    internal void Stage(string stage) { Volatile.Write(ref _stageAt, MonoClock.Us); Volatile.Write(ref _stage, stage); }
    internal void Stages(long gate, long decode, long admit, long output)
    { Max(ref _gateUs,gate); Max(ref _decodeUs,decode); Max(ref _admitUs,admit); Max(ref _outputUs,output); }
    internal readonly record struct Evidence(long Received, long Overflow, long Invalid, long Resets,
        long Queued, long SocketAge, long Queue, long Work, long Gate, long Decode, long Admit,
        long Output, string Stage, long StageAge, bool Reader, bool Consumer)
    {
        internal string Format() =>
            $"received={Received} overflow={Overflow} invalid-size={Invalid} peer-resets={Resets} queued={Queued}/{Capacity}; " +
            $"last-socket-age-us={SocketAge}; max-queue-us={Queue} max-work-us={Work} " +
            $"max-gate-us={Gate} max-auth-us={Decode} max-admission-us={Admit} max-output-us={Output}; " +
            $"stage={Stage} stage-age-us={StageAge}; threads={Reader}/{Consumer}";
    }

    internal Evidence Capture(long now)
    {
        long last = Interlocked.Read(ref _lastReceiveUs);
        return new(Received, Overflow, Invalid, Interlocked.Read(ref _peerResets),
            Math.Clamp(Interlocked.Read(ref _head)-Interlocked.Read(ref _tail),0,Capacity),
            last == 0 ? -1 : Math.Max(0,now-last), Interlocked.Read(ref _maxQueueUs),
            Interlocked.Read(ref _maxWorkUs), Interlocked.Read(ref _gateUs), Interlocked.Read(ref _decodeUs),
            Interlocked.Read(ref _admitUs), Interlocked.Read(ref _outputUs), Volatile.Read(ref _stage),
            Math.Max(0,now-Interlocked.Read(ref _stageAt)), ReaderAlive, ConsumerAlive);
    }
    internal string Report() => Capture(MonoClock.Us).Format();

    private void Read()
    {
        _latency?.RecordWorker("udp-ingress");
        var trace = _trace;
        try
        {
            trace?.Start(reader: true);
            var address = new SocketAddress(_socket.AddressFamily);
            int capacity = address.Size;
#if DB11
            var worker = new InterruptionWindow.Worker();
            var experiment = _latency?.Experiment;
            long previous = 0;
#endif
            while (Volatile.Read(ref _running) != 0)
            {
                long head = _head;
                var slot = _ring[(int)(head % Storage)];
                byte[] buffer = slot.Bytes;
                address.Size = capacity; // ReceiveFrom replaces Size with the returned sockaddr length.
                int count;
#if DB11
                worker.Sample(experiment?.Window,"udp-ingress");
                long call = experiment?.Window?.Running == true ? MonoClock.Us : 0;
#endif
                try { count = _socket.ReceiveFrom(buffer, SocketFlags.None, address); }
                catch (SocketException ex) when (OperatingSystem.IsWindows() && ex.SocketErrorCode == SocketError.ConnectionReset)
                {
                    // Winsock can report ICMP Port Unreachable on the next receive after
                    // feedback was sent to a phone that closed its UDP socket.
                    Interlocked.Increment(ref _peerResets);
                    continue;
                }
                catch (SocketException ex) when (ex.SocketErrorCode == SocketError.MessageSize)
                {
                    trace?.Reader(FlightKind.ADMISSION_READER_DROP, default, -1, _head, Volatile.Read(ref _tail), 0, flags: 3);
                    Interlocked.Increment(ref _invalid); continue;
                }
                long at = MonoClock.Us;
#if DB11
                if (call != 0 && previous != 0 && at - previous >= 5000)
                    experiment!.Record(new(LatencyTrace.Stage.ReceiveGap, 0, 0, null, previous, call, at));
                previous = at;
#endif
                Interlocked.Exchange(ref _lastReceiveUs, at); Interlocked.Increment(ref _received);
                if (count is not (InputPacket.Size or InputPacket.ButtonSize or DigitalPacket.Size) || !DatagramSource.TryRead(address, out var endpoint))
                {
                    trace?.Reader(FlightKind.ADMISSION_SOCKET_READ, default, -1, _head, Volatile.Read(ref _tail), at,
                        flags: count, timeUs: at);
                    trace?.Reader(FlightKind.ADMISSION_READER_DROP, default, -1, _head, Volatile.Read(ref _tail), at, flags: 1);
                    Interlocked.Increment(ref _invalid);
                    continue;
                }
                long tail = Volatile.Read(ref _tail);
                var packet = trace != null ? AdmissionTrace.Header.Read(buffer.AsSpan(0, count)) : default;
                trace?.Reader(FlightKind.ADMISSION_SOCKET_READ, packet, -1, head, tail, at, flags: count, timeUs: at);
                if (head - tail >= Capacity)
                {
                    trace?.Reader(FlightKind.ADMISSION_READER_DROP, packet, -1, head, tail, at, flags: 2);
                    long drops = Interlocked.Increment(ref _overflow);
#if DB11
                    // Unauthenticated header for correlation only. Never feed into admission.
                    if (experiment != null && drops <= 64)
                    {
                        var hint = AdmissionTrace.Header.Read(buffer.AsSpan(0, count));
                        experiment.Record(new(LatencyTrace.Stage.IngressDrop, hint.Session, hint.Sequence,
                            null, at, head, tail, drops, count));
                    }
#endif
                    FlightRecording.Record(FlightKind.INPUT_ARRIVAL, MonoClock.Us, a: drops,
                        reason: FlightReason.QUEUE, incident: true);
                    continue;
                }
                slot.Endpoint = endpoint; slot.ReceivedUs = at; slot.Length = count;
                Volatile.Write(ref _head,head+1);
                trace?.Reader(FlightKind.ADMISSION_PUBLISHED, packet, head, head + 1, Volatile.Read(ref _tail), at);
                trace?.Reader(FlightKind.ADMISSION_SET_ENTER, packet, head, head + 1, Volatile.Read(ref _tail), at);
                bool signaled = _available.Set();
                trace?.Reader(FlightKind.ADMISSION_SET_RETURN, packet, head, head + 1, Volatile.Read(ref _tail), at,
                    flags: signaled ? 1 : 0);
            }
        }
        catch (Exception ex) when (ex is SocketException or ObjectDisposedException)
        { if (Volatile.Read(ref _running)!=0) Interlocked.CompareExchange(ref _failure,ex,null); }
        finally
        {
            Interlocked.Exchange(ref _running,0); _available.Set();
            trace?.Exit(reader: true);
            Finished();
            AfterWorkerCleanupForTest?.Invoke();
        }
    }
    // Compile the long-lived admission loop once at startup to avoid an OSR pause while draining input.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void Process()
    {
        _latency?.RecordWorker("udp-admission");
        byte[] legacy = new byte[InputPacket.Size];
        byte[] buttons = new byte[InputPacket.ButtonSize];
        byte[] digital = new byte[DigitalPacket.Size];
        var trace = _trace;
        try
        {
            trace?.Start(reader: false);
#if DB11
            var worker=new InterruptionWindow.Worker();
#endif
            while (Volatile.Read(ref _running)!=0)
            {
#if DB11
                worker.Sample(_latency?.Experiment?.Window,"udp-admission");
#endif
                long tail = _tail;
                trace?.Ring(FlightKind.ADMISSION_RING_CHECK, Volatile.Read(ref _head), tail);
                long head = Volatile.Read(ref _head);
                if (tail == head)
                {
                    Stage("idle");
                    trace?.Ring(FlightKind.ADMISSION_WAIT_ENTER, head, tail);
                    bool woke = _available.WaitOne();
                    trace?.Ring(FlightKind.ADMISSION_WAIT_RETURN, Volatile.Read(ref _head), tail, woke ? 1 : 0);
                    continue;
                }
                var slot = _ring[(int)(tail % Storage)];
                byte[] buffer = slot.Length == InputPacket.Size ? legacy : slot.Length == DigitalPacket.Size ? digital : buttons;
                slot.Bytes.AsSpan(0, slot.Length).CopyTo(buffer);
                trace?.BeginConsume(buffer, tail, head, slot.ReceivedUs);
                var endpoint = slot.Endpoint; long at = slot.ReceivedUs;
                Volatile.Write(ref _tail,tail+1); // Copy first: producer may now reuse this slot.
                trace?.Dequeued(Volatile.Read(ref _head), tail+1);
                long start = MonoClock.Us; Max(ref _maxQueueUs,Math.Max(0,start-at)); Stage("processing");
                trace?.Consumer(FlightKind.ADMISSION_PROCESS_CALL);
                _process(buffer,endpoint,at);
                trace?.Consumer(FlightKind.ADMISSION_PROCESS_RETURN);
                Max(ref _maxWorkUs,Math.Max(0,MonoClock.Us-start)); Stage("idle");
            }
        }
        catch (Exception ex) { Interlocked.CompareExchange(ref _failure,ex,null); }
        finally
        {
            Interlocked.Exchange(ref _running,0);
            try
            {
                if (_failure != null) _failed(_failure);
            }
            finally
            {
                _socket.Dispose();
                trace?.Exit(reader: false);
                Finished();
                AfterWorkerCleanupForTest?.Invoke();
            }
        }
    }
    private void Finished()
    {
        if (Interlocked.Decrement(ref _remaining) != 0) return;
        // The last worker cannot join itself. Retire both actual threads from
        // a short-lived reaper, including when the managed pool is saturated.
        new Thread(CompleteRetirement) { IsBackground = true, Name = "DriveBench UDP retirement" }.Start();
    }

    private void CompleteRetirement()
    {
        _reader?.Join();
        _consumer?.Join();
        _available.Dispose();
        _done.TrySetResult();
    }
}
