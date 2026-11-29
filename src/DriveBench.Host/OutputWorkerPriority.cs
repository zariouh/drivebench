using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace DriveBench.Host;

internal static class OutputWorkerPriority
{
    [SupportedOSPlatform("windows")]
    internal static void Apply(Action<string>? log)
    {
        // Called by the dedicated LongRunning worker before it enters the output loop.
        ThreadStateException? failure = null;
        try { Thread.CurrentThread.Priority = ThreadPriority.AboveNormal; }
        catch (ThreadStateException ex) { failure = ex; }
        if (log == null) return;

        const int aboveNormal = 1;
        const int errorReturn = int.MaxValue;
        int actual = GetThreadPriority(GetCurrentThread());
        int queryError = actual == errorReturn ? Marshal.GetLastPInvokeError() : 0;
        string result = failure != null || (actual != aboveNormal && actual != errorReturn) ? "failed"
            : actual == errorReturn ? "unverified" : "applied";
        string observed = actual switch
        {
            aboveNormal => "AboveNormal",
            0 => "Normal",
            errorReturn => "unavailable",
            _ => actual.ToString(System.Globalization.CultureInfo.InvariantCulture)
        };
        log($"worker-tid={GetCurrentThreadId()} worker-priority-requested=AboveNormal " +
            $"worker-priority-observed={observed} worker-priority-result={result}" +
            (actual == errorReturn ? $" win32-query-error={queryError}" : "") +
            (failure != null ? $" set-error={failure.Message}" : ""));
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern nint GetCurrentThread();

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern int GetThreadPriority(nint thread);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern uint GetCurrentThreadId();
}
