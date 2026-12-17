using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace DriveBench.Host;

/// <summary>A one-shot Windows wakeup for movement spacing, source expiry and button deadlines.</summary>
internal sealed class MovementWakeTimer : IDisposable
{
    private MovementWakeTimer(SafeWaitHandle handle) => Handle = new TimerHandle(handle);
    public WaitHandle Handle { get; }

    public static MovementWakeTimer? TryCreate() => TryCreate(out _);

    public static MovementWakeTimer? TryCreate(out int? error)
    {
        error = null;
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17134)) return null;
        const uint highResolution = 0x2;
        const uint synchronize = 0x100000;
        const uint modifyState = 0x2;
        var handle = CreateWaitableTimerEx(IntPtr.Zero, null, highResolution, synchronize | modifyState);
        if (!handle.IsInvalid) return new(handle);
        error = Marshal.GetLastPInvokeError();
        handle.Dispose();
        return null;
    }

    public bool Arm(long deadline, long now) => Arm(deadline, now, out _);

    public bool Arm(long deadline, long now, out int error)
    {
        // Setting the timer again resets its signal. Idle waits exclude this handle.
        long dueTime = -(long)Math.Ceiling((deadline - now) * (10_000_000d / Stopwatch.Frequency));
        bool armed = SetWaitableTimer(Handle.SafeWaitHandle, in dueTime, 0, IntPtr.Zero, IntPtr.Zero, false);
        error = armed ? 0 : Marshal.GetLastPInvokeError();
        return armed;
    }

    public void Dispose() => Handle.Dispose();

    private sealed class TimerHandle : WaitHandle
    {
        public TimerHandle(SafeWaitHandle handle) => SafeWaitHandle = handle;
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateWaitableTimerExW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeWaitHandle CreateWaitableTimerEx(IntPtr attributes, string? name, uint flags, uint access);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWaitableTimer(SafeWaitHandle timer, in long dueTime, int period,
        IntPtr completion, IntPtr argument, [MarshalAs(UnmanagedType.Bool)] bool resume);
}
