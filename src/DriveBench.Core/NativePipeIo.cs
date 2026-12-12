using System.ComponentModel;
#if DRIVEBENCH_IPC_BOUNDARIES
using System.Diagnostics;
#endif
using System.IO.Pipes;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace DriveBench.Core;

public static class IpcExecution
{
    public const string EnvironmentVariable = "DRIVEBENCH_IPC_MODE";
#if DRIVEBENCH_EXECUTION_LAB
    public static string Mode => Environment.GetEnvironmentVariable(EnvironmentVariable) switch
    {
        "reader" => "reader",
        "writer" => "writer",
        "both" => "both",
        _ => "async"
    };
#else
    public static string Mode => OperatingSystem.IsWindows() ? "both" : "async";
#endif

    public static bool DedicatedReader => Mode is "reader" or "both";
    public static bool DedicatedWriter => Mode is "writer" or "both";
}

/// <summary>One direction, one owner, one outstanding overlapped operation on a Windows pipe.</summary>
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public sealed unsafe class NativePipeIo : IDisposable
{
    private const int IoPending = 997;
    private readonly SafePipeHandle _pipe;
    private readonly ManualResetEvent _completed = new(false);
    private readonly WaitHandle[] _waits;
    private readonly CancellationToken _token;

    public NativePipeIo(PipeStream pipe, CancellationToken token)
    {
        if (!pipe.IsAsync) throw new ArgumentException("The pipe must use overlapped I/O", nameof(pipe));
        _pipe = pipe.SafePipeHandle;
        _token = token;
        _waits = [_completed, token.WaitHandle];
    }

#if DRIVEBENCH_IPC_BOUNDARIES
    public void ReadExactly(Span<byte> buffer)
    {
        IpcBoundaryTrace.NativeTransfer timing = default;
        ReadExactly(buffer, ref timing);
    }

    public void Write(ReadOnlySpan<byte> buffer)
    {
        IpcBoundaryTrace.NativeTransfer timing = default;
        Write(buffer, ref timing);
    }

    public void ReadExactly(Span<byte> buffer, ref IpcBoundaryTrace.NativeTransfer timing) =>
        Transfer(ref MemoryMarshal.GetReference(buffer), buffer.Length, false, ref timing);

    public void Write(ReadOnlySpan<byte> buffer, ref IpcBoundaryTrace.NativeTransfer timing) =>
        Transfer(ref MemoryMarshal.GetReference(buffer), buffer.Length, true, ref timing);

    private void Transfer(ref byte first, int length, bool write, ref IpcBoundaryTrace.NativeTransfer timing)
#else
    public void ReadExactly(Span<byte> buffer) => Transfer(ref MemoryMarshal.GetReference(buffer), buffer.Length, write: false);
    public void Write(ReadOnlySpan<byte> buffer) => Transfer(ref MemoryMarshal.GetReference(buffer), buffer.Length, write: true);

    private void Transfer(ref byte first, int length, bool write)
#endif
    {
        bool retained = false;
        try
        {
            _pipe.DangerousAddRef(ref retained);
            nint handle = _pipe.DangerousGetHandle();
            fixed (byte* bytes = &first)
            {
                for (int offset = 0; offset < length;)
                {
                    _token.ThrowIfCancellationRequested();
                    _completed.Reset();
                    // Suppress IOCP delivery for this operation even when the other direction
                    // uses PipeStream's managed completion port on this same handle.
                    NativeOverlapped operation = new() { EventHandle = _completed.SafeWaitHandle.DangerousGetHandle() | 1 };
#if DRIVEBENCH_IPC_BOUNDARIES
                    if (timing.Enabled && timing.Calls++ == 0) timing.FirstApi = Stopwatch.GetTimestamp();
#endif
                    bool done = write
                        ? WriteFile(handle, bytes + offset, (uint)(length - offset), null, &operation)
                        : ReadFile(handle, bytes + offset, (uint)(length - offset), null, &operation);
                    if (!done)
                    {
                        int error = Marshal.GetLastPInvokeError();
                        if (error != IoPending) throw PipeError(error);
#if DRIVEBENCH_IPC_BOUNDARIES
                        long pendingAt = timing.Enabled ? Stopwatch.GetTimestamp() : 0;
                        if (timing.Enabled && timing.PendingCalls++ == 0) timing.FirstPending = pendingAt;
#endif
                        try
                        {
                            if (WaitHandle.WaitAny(_waits) != 0) _token.ThrowIfCancellationRequested();
#if DRIVEBENCH_IPC_BOUNDARIES
                            if (timing.Enabled)
                            {
                                timing.LastWaitReturn = Stopwatch.GetTimestamp();
                                timing.PendingWaitTicks += timing.LastWaitReturn - pendingAt;
                            }
#endif
                        }
                        catch
                        {
                            // Cancellation may race success. Await the actual I/O event before
                            // the OVERLAPPED, pinned buffer or retained handle can go out of scope.
                            CancelIoEx(handle, &operation);
                            _completed.WaitOne();
                            GetOverlappedResult(handle, &operation, out _, wait: false);
                            throw;
                        }
                    }
                    if (!GetOverlappedResult(handle, &operation, out uint transferred, wait: false))
                        throw PipeError(Marshal.GetLastPInvokeError());
#if DRIVEBENCH_IPC_BOUNDARIES
                    if (timing.Enabled) timing.LastCompletion = Stopwatch.GetTimestamp();
#endif
                    if (transferred == 0) throw new EndOfStreamException("Output pipe closed");
                    offset += (int)transferred;
                }
            }
        }
        finally { if (retained) _pipe.DangerousRelease(); }
    }

    private static IOException PipeError(int error) =>
        new("Output pipe operation failed", new Win32Exception(error));

    public void Dispose() => _completed.Dispose();

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ReadFile(nint handle, byte* buffer, uint length, uint* transferred, NativeOverlapped* operation);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WriteFile(nint handle, byte* buffer, uint length, uint* transferred, NativeOverlapped* operation);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CancelIoEx(nint handle, NativeOverlapped* operation);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetOverlappedResult(nint handle, NativeOverlapped* operation, out uint transferred,
        [MarshalAs(UnmanagedType.Bool)] bool wait);
}
