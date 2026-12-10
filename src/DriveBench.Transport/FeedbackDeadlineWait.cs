using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace DriveBench.Transport;

/// <summary>Worker-owned Windows one-shot timer with ordinary timeout fallback.</summary>
internal sealed class FeedbackDeadlineWait : IDisposable
{
    internal enum Wake { Work, Timer, Timeout, Cancelled, Due }
    private readonly SemaphoreSlim _work;
    private readonly CancellationToken _stop;
    private readonly Func<long> _now;
    private readonly Func<SafeWaitHandle, long, bool> _arm;
    private readonly WaitHandle[]? _handles;
    private WaitHandle? _timer;
    internal int InitializationError { get; }
    internal bool HighResolution => _timer != null;
    internal int Failure { get; private set; }

    internal FeedbackDeadlineWait(SemaphoreSlim work, CancellationToken stop, Func<long> now,
        bool allowNative = true, Func<SafeWaitHandle, long, bool>? arm = null)
    {
        _work = work;
        _stop = stop;
        _now = now;
        _arm = arm ?? Arm;
        if (!allowNative || !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17134)) return;

        var handle = CreateWaitableTimerEx(IntPtr.Zero, null, 2, 0x100002);
        if (handle.IsInvalid)
        {
            InitializationError = Marshal.GetLastPInvokeError();
            handle.Dispose();
            return;
        }
        _timer = new TimerHandle(handle);
        _handles = [stop.WaitHandle, work.AvailableWaitHandle, _timer];
    }

    internal Wake Wait(long deadline)
    {
        if (_stop.IsCancellationRequested) return Wake.Cancelled;
        if (_work.Wait(0)) return Wake.Work;
        long remaining = deadline - _now();
        if (remaining <= 0) return Wake.Due;

        if (_timer != null)
        {
            // Relative 100 ns units. Rearming clears any earlier timer signal.
            if (_arm(_timer.SafeWaitHandle, -10 * remaining))
            {
                try
                {
                    switch (WaitHandle.WaitAny(_handles!))
                    {
                        case 0: return Wake.Cancelled;
                        case 1: _work.Wait(0); return Wake.Work;
                        case 2: return Wake.Timer;
                    }
                }
                catch (Win32Exception error) { DisableTimer(error.NativeErrorCode); }
                catch (InvalidOperationException) { DisableTimer(-1); }
            }
            else DisableTimer(Marshal.GetLastPInvokeError());
        }

        remaining = deadline - _now();
        if (remaining <= 0) return Wake.Due;
        try
        {
            int delay = (int)Math.Min(int.MaxValue, (remaining + 999) / 1000);
            return _work.Wait(delay, _stop) ? Wake.Work : Wake.Timeout;
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested) { return Wake.Cancelled; }
    }

    private void DisableTimer(int error)
    {
        Failure = error == 0 ? -1 : error;
        Dispose();
    }

    public void Dispose()
    {
        _timer?.Dispose();
        _timer = null;
    }

    private static bool Arm(SafeWaitHandle timer, long due) =>
        SetWaitableTimer(timer, in due, 0, IntPtr.Zero, IntPtr.Zero, false);

    private sealed class TimerHandle : WaitHandle
    {
        internal TimerHandle(SafeWaitHandle handle) => SafeWaitHandle = handle;
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateWaitableTimerExW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeWaitHandle CreateWaitableTimerEx(IntPtr attributes, string? name, uint flags, uint access);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWaitableTimer(SafeWaitHandle timer, in long dueTime, int period,
        IntPtr completion, IntPtr argument, [MarshalAs(UnmanagedType.Bool)] bool resume);
}
