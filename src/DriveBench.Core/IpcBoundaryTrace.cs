#if DRIVEBENCH_IPC_BOUNDARIES
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

namespace DriveBench.Core;

/// <summary>Opt-in investigation build. Each lane has one producer and exports only at retirement.</summary>
public static class IpcBoundaryTrace
{
    public const string DirectoryVariable = "DRIVEBENCH_IPC_BOUNDARIES_DIR";
    private const int LaneLimit = 32, ByteLimit = 64 * 1024 * 1024;
    private static readonly string? DirectoryPath = Environment.GetEnvironmentVariable(DirectoryVariable);
    private static readonly List<Lane> Lanes = new(12);
    private static int _reservedBytes, _deniedLanes;
    public static readonly bool OriginalReadiness = Environment.GetEnvironmentVariable("DRIVEBENCH_TRACE_ORIGINAL_SLOT") == "1";
    public static bool Enabled => !string.IsNullOrWhiteSpace(DirectoryPath);

    static IpcBoundaryTrace()
    {
        if (Enabled) AppDomain.CurrentDomain.ProcessExit += (_, _) => Export();
    }

    public static Lane? Open(string name, string columns, string identity = "", int capacity = 65_536)
    {
        if (!Enabled) return null;
        lock (Lanes)
        {
            int width = columns.Count(c => c == ',') + 1;
            long bytes = (long)width * capacity * sizeof(long);
            if (Lanes.Count >= LaneLimit || bytes > ByteLimit - _reservedBytes)
            {
                _deniedLanes++;
                return null;
            }
            var lane = new Lane(name, columns, identity, capacity, width);
            Lanes.Add(lane);
            _reservedBytes += (int)bytes;
            return lane;
        }
    }

    /// <summary>Scope metadata uses raw Stopwatch ticks in the local OS monotonic domain.</summary>
    public sealed class Lane
    {
        private readonly int _threadId = OperatingSystem.IsWindows() ? unchecked((int)GetCurrentThreadId()) : Environment.CurrentManagedThreadId;
        private readonly string _name, _columns, _identity;
        private readonly int _width, _capacity;
        private readonly long[] _data;
        private int _attempts;

        internal Lane(string name, string columns, string identity, int capacity, int width)
        {
            _name = name; _columns = columns; _identity = identity; _capacity = capacity;
            _width = width;
            _data = new long[_width * capacity];
        }

        public void Add(ReadOnlySpan<long> fields)
        {
            int row = _attempts;
            if (row < _capacity) fields.CopyTo(_data.AsSpan(row * _width, _width));
            // Publish a row only after copying. Workers normally retire before export.
            Volatile.Write(ref _attempts, row + 1);
        }

        internal void Save(string path, int lane)
        {
            int attempted = Volatile.Read(ref _attempts);
            using var writer = new StreamWriter(Path.Combine(path, $"ipc-{_name}-{Environment.ProcessId}-{lane}.csv"));
            writer.WriteLine(FormattableString.Invariant($"# ipc-boundary-v1,{Stopwatch.Frequency},{Environment.ProcessId},{_threadId},{attempted},{Math.Max(0, attempted - _capacity)},{_identity}"));
            writer.WriteLine(_columns);
            for (int row = 0; row < Math.Min(attempted, _capacity); row++)
            {
                for (int col = 0; col < _width; col++)
                {
                    if (col != 0) writer.Write(',');
                    writer.Write(_data[row * _width + col].ToString(CultureInfo.InvariantCulture));
                }
                writer.WriteLine();
            }
        }
    }

    public struct NativeTransfer(bool enabled)
    {
        public readonly bool Enabled = enabled;
        public int Calls, PendingCalls;
        public long FirstApi, FirstPending, LastWaitReturn, LastCompletion, PendingWaitTicks;
    }

    public struct Admission(bool enabled)
    {
        public readonly bool Enabled = enabled;
        public long Attempt, Entered, Published;
    }

    private static void Export()
    {
        try
        {
            Directory.CreateDirectory(DirectoryPath!);
            lock (Lanes)
            {
                File.WriteAllText(Path.Combine(DirectoryPath!, $"ipc-coverage-{Environment.ProcessId}.txt"),
                    FormattableString.Invariant($"lanes={Lanes.Count} denied_lanes={_deniedLanes} payload_bytes={_reservedBytes} payload_limit_bytes={ByteLimit}"));
                for (int i = 0; i < Lanes.Count; i++) Lanes[i].Save(DirectoryPath!, i);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Console.Error.WriteLine($"IPC boundary export incomplete: {error.GetType().Name}");
        }
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern uint GetCurrentThreadId();
}
#endif
