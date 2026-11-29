using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace DriveBench.Host;

/// <summary>A one-shot Windows wakeup for the short movement spacing wait.</summary>
internal sealed class MovementWakeTimer : IDisposable
{
    private MovementWakeTimer(SafeWaitHandle handle) => Handle = new TimerHandle(handle);
    public WaitHandle Handle { get; }

    public static MovementWakeTimer? TryCreate()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17134)) return null;
        const uint highResolution = 0x2;
        const uint synchronize = 0x100000;
        const uint modifyState = 0x2;
        var handle = CreateWaitableTimerEx(IntPtr.Zero, null, highResolution, synchronize | modifyState);
        if (!handle.IsInvalid) return new(handle);
        handle.Dispose();
        return null;
    }

    public bool Arm(long deadline, long now)
    {
        // Setting the timer again resets its signal. Idle waits exclude this handle.
        long dueTime = -(long)Math.Ceiling((deadline - now) * (10_000_000d / Stopwatch.Frequency));
        return SetWaitableTimer(Handle.SafeWaitHandle, in dueTime, 0, IntPtr.Zero, IntPtr.Zero, false);
    }

    public void Dispose() => Handle.Dispose();

    private sealed class TimerHandle : WaitHandle
    {
        public TimerHandle(SafeWaitHandle handle) => SafeWaitHandle = handle;
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateWaitableTimerExW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern SafeWaitHandle CreateWaitableTimerEx(IntPtr attributes, string? name, uint flags, uint access);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWaitableTimer(SafeWaitHandle timer, in long dueTime, int period,
        IntPtr completion, IntPtr argument, [MarshalAs(UnmanagedType.Bool)] bool resume);
}
