using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace DriveBench.Core;

/// <summary>One outstanding Windows UDP send. The receiving side continues using the same bound socket.</summary>
[SupportedOSPlatform("windows")]
public sealed unsafe class NativeFeedbackSend : IDisposable
{
    private const int Pending = 997;
    private readonly ManualResetEvent _completed = new(false);
    private readonly ManualResetEvent _cancelled = new(false);
    private readonly WaitHandle[] _wait;
    private readonly SafeSocketHandle _socket;
    private IPEndPoint? _endpoint;
    private SocketAddress? _address;

    public NativeFeedbackSend(Socket socket)
    {
        _socket = socket.SafeHandle;
        _wait = [_cancelled, _completed];
    }

    public void Send(byte[] payload, IPEndPoint destination, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!ReferenceEquals(destination, _endpoint))
        {
            _address = destination.Serialize();
            _endpoint = destination;
        }

        bool retained = false;
        try
        {
            _socket.DangerousAddRef(ref retained);
            nint handle = _socket.DangerousGetHandle();
            fixed (byte* bytes = payload, address = _address!.Buffer.Span)
            {
                _completed.Reset();
                NativeOverlapped operation = new() { EventHandle = _completed.SafeWaitHandle.DangerousGetHandle() | 1 };
                Buffer buffer = new() { Length = (uint)payload.Length, Data = bytes };
                // Separate, event-signalled completion even if Winsock is bound to IOCP elsewhere.
                int result = WSASendTo(handle, &buffer, 1, null, 0, address, _address.Size, &operation, 0);
                if (result != 0)
                {
                    int error = Marshal.GetLastPInvokeError();
                    if (error != Pending) throw new SocketException(error);
                    try
                    {
                        _cancelled.Reset();
                        using var registration = token.UnsafeRegister(static signal => ((ManualResetEvent)signal!).Set(), _cancelled);
                        WaitHandle.WaitAny(_wait);
                        token.ThrowIfCancellationRequested();
                    }
                    catch
                    {
                        // Drain this operation before releasing its stack storage or buffer.
                        CancelIoEx(handle, &operation);
                        _completed.WaitOne();
                        throw;
                    }
                }
                if (!WSAGetOverlappedResult(handle, &operation, out uint sent, false, out _))
                    throw new SocketException(Marshal.GetLastPInvokeError());
                if (sent != payload.Length) throw new SocketException((int)SocketError.MessageSize);
            }
        }
        finally { if (retained) _socket.DangerousRelease(); }
    }

    public void Dispose()
    {
        _cancelled.Dispose();
        _completed.Dispose();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Buffer { internal uint Length; internal byte* Data; }

    [DllImport("ws2_32.dll", SetLastError = true)]
    private static extern int WSASendTo(nint socket, Buffer* buffers, uint count, uint* sent, uint flags,
        byte* address, int addressSize, NativeOverlapped* operation, nint completion);

    [DllImport("ws2_32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WSAGetOverlappedResult(nint socket, NativeOverlapped* operation, out uint transferred,
        [MarshalAs(UnmanagedType.Bool)] bool wait, out uint flags);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CancelIoEx(nint handle, NativeOverlapped* operation);
}
