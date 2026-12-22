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
    private readonly AutoResetEvent _available = new(false);
    private readonly TaskCompletionSource _done = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Thread? _reader, _consumer;
    private long _head, _tail, _received, _overflow, _invalid, _peerResets, _lastReceiveUs;
    private int _running = 1, _remaining = 2;
    private Exception? _failure;
    internal ReceiveWorker(Socket socket, Action<byte[], DatagramSource, long> process, Action<Exception> failed)
    { _socket = socket; _process = process; _failed = failed; }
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
    internal readonly record struct Evidence(long Received, long Overflow, long Invalid, long Resets,
        long Queued, long SocketAge, bool Reader, bool Consumer)
    {
        internal string Format() =>
            $"received={Received} overflow={Overflow} invalid-size={Invalid} peer-resets={Resets} queued={Queued}/{Capacity}; " +
            $"last-socket-age-us={SocketAge}; threads={Reader}/{Consumer}";
    }

    internal Evidence Capture(long now)
    {
        long last = Interlocked.Read(ref _lastReceiveUs);
        return new(Received, Overflow, Invalid, Interlocked.Read(ref _peerResets),
            Math.Clamp(Interlocked.Read(ref _head)-Interlocked.Read(ref _tail),0,Capacity),
            last == 0 ? -1 : Math.Max(0,now-last), ReaderAlive, ConsumerAlive);
    }
    internal string Report() => Capture(MonoClock.Us).Format();

    private void Read()
    {
        try
        {
            var address = new SocketAddress(_socket.AddressFamily);
            int capacity = address.Size;
            while (Volatile.Read(ref _running) != 0)
            {
                long head = _head;
                var slot = _ring[(int)(head % Storage)];
                byte[] buffer = slot.Bytes;
                address.Size = capacity; // ReceiveFrom replaces Size with the returned sockaddr length.
                int count;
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
                    Interlocked.Increment(ref _invalid); continue;
                }
                long at = MonoClock.Us;
                Interlocked.Exchange(ref _lastReceiveUs, at); Interlocked.Increment(ref _received);
                if (count is not (InputPacket.Size or InputPacket.ButtonSize or DigitalPacket.Size) || !DatagramSource.TryRead(address, out var endpoint))
                {
                    Interlocked.Increment(ref _invalid);
                    continue;
                }
                long tail = Volatile.Read(ref _tail);
                if (head - tail >= Capacity)
                {
                    Interlocked.Increment(ref _overflow);
                    continue;
                }
                slot.Endpoint = endpoint; slot.ReceivedUs = at; slot.Length = count;
                Volatile.Write(ref _head,head+1);
                _available.Set();
            }
        }
        catch (Exception ex) when (ex is SocketException or ObjectDisposedException)
        { if (Volatile.Read(ref _running)!=0) Interlocked.CompareExchange(ref _failure,ex,null); }
        finally
        {
            Interlocked.Exchange(ref _running,0); _available.Set();
            Finished();
            AfterWorkerCleanupForTest?.Invoke();
        }
    }
    // Compile the long-lived admission loop once at startup to avoid an OSR pause while draining input.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void Process()
    {
        byte[] legacy = new byte[InputPacket.Size];
        byte[] buttons = new byte[InputPacket.ButtonSize];
        byte[] digital = new byte[DigitalPacket.Size];
        try
        {
            while (Volatile.Read(ref _running)!=0)
            {
                long tail = _tail;
                long head = Volatile.Read(ref _head);
                if (tail == head)
                {
                    _available.WaitOne();
                    continue;
                }
                var slot = _ring[(int)(tail % Storage)];
                byte[] buffer = slot.Length == InputPacket.Size ? legacy : slot.Length == DigitalPacket.Size ? digital : buttons;
                slot.Bytes.AsSpan(0, slot.Length).CopyTo(buffer);
                var endpoint = slot.Endpoint; long at = slot.ReceivedUs;
                Volatile.Write(ref _tail,tail+1); // Copy first: producer may now reuse this slot.
                _process(buffer,endpoint,at);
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
