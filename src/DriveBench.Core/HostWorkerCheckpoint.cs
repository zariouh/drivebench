using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace DriveBench.Core;

public enum HostWorkerPhase
{
    Started = 1,
    SelectionGateEnter, SelectionGateAcquired,
    WaitEnter, WaitReturn, WaitSkipped,
    OutputSkippedExpired,
    BackendSubmitEnter, BackendSubmitReturn, ReadbackEnter, ReadbackReturn,
    StatusGateEnter, StatusGateAcquired,
    CompletionPublishEnter, CompletionPublishReturn, PipeStatusPrepared,
    WorkerStopped, WorkerFaulted
}

/// <summary>One latest checkpoint, separate from the functional completion mailbox.</summary>
public sealed unsafe class HostWorkerCheckpoint : IDisposable
{
    public const string DisableVariable = "DRIVEBENCH_DISABLE_WORKER_CHECKPOINT";
    public const int FormatVersion = 1;
    internal const int Size = 48;
    private readonly MemoryMappedViewAccessor _view;
    private readonly MemoryMappedFile? _ownedMap;
    private byte* _slot;
    private long _revision;

    // The per-Host map name supplies the instance GUID. All cells are naturally aligned.
    private ref long Revision => ref *(long*)_slot;
    private ref long PhaseTicks => ref *(long*)(_slot + 8);
    private ref long LastPublishedTicks => ref *(long*)(_slot + 16);
    private ref int Version => ref *(int*)(_slot + 24);
    private ref int Phase => ref *(int*)(_slot + 28);
    private ref int ProcessId => ref *(int*)(_slot + 32);
    private ref uint ThreadId => ref *(uint*)(_slot + 36);
    private ref long PublishReturnTicks => ref *(long*)(_slot + 40);

    internal HostWorkerCheckpoint(MemoryMappedFile map, bool writer, bool ownsMap = false)
    {
        _view = map.CreateViewAccessor(0, Size, writer ? MemoryMappedFileAccess.ReadWrite : MemoryMappedFileAccess.Read);
        byte* address = null;
        try { _view.SafeMemoryMappedViewHandle.AcquirePointer(ref address); }
        catch { _view.Dispose(); throw; }
        _slot = address + _view.PointerOffset;
        _ownedMap = ownsMap ? map : null;
    }

    public static HostWorkerCheckpoint? TryOpen(string instance, bool supervisor)
    {
        if (!OperatingSystem.IsWindows() || !Environment.Is64BitProcess) return null;
        if (supervisor && Environment.GetEnvironmentVariable(DisableVariable) == "1") return null;
        try { return OpenWindows(instance, supervisor); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
            or NotSupportedException or System.Security.SecurityException or OutOfMemoryException) { return null; }
    }

    [SupportedOSPlatform("windows")]
    private static HostWorkerCheckpoint OpenWindows(string instance, bool supervisor)
    {
        string name = "Local\\" + instance + "-worker-phase-v1";
        var map = supervisor ? MemoryMappedFile.CreateNew(name, Size)
            : MemoryMappedFile.OpenExisting(name, MemoryMappedFileRights.ReadWrite);
        try { return new(map, writer: !supervisor, ownsMap: true); }
        catch { map.Dispose(); throw; }
    }

    public void Start()
    {
        Version = FormatVersion;
        ProcessId = Environment.ProcessId;
        ThreadId = OperatingSystem.IsWindows() ? GetCurrentThreadId() : 0;
        Mark(HostWorkerPhase.Started);
    }

    public void Mark(HostWorkerPhase phase, long publishedTicks = 0)
    {
        long at = Stopwatch.GetTimestamp();
        long next = _revision + 2;
        // Odd means incomplete, even is a commit. Exchange orders the odd mark before
        // the payload stores. The release store commits the payload before the even mark.
        Interlocked.Exchange(ref Revision, next - 1);
        PhaseTicks = at;
        Phase = (int)phase;
        if (publishedTicks != 0)
        {
            LastPublishedTicks = publishedTicks;
            PublishReturnTicks = at;
        }
        Volatile.Write(ref Revision, next);
        _revision = next;
    }

    public enum ReadResult { Stable, Missing, Busy, Invalid }
    public readonly record struct Snapshot(long Sequence, HostWorkerPhase Phase, long Ticks,
        long LastPublishedTicks, long PublishReturnTicks, int ProcessId, uint ThreadId);

    // The caller samples once after the watchdog decision. A killed writer can leave an odd
    // revision indefinitely, so bound retries and report that state explicitly.
    public ReadResult Read(out Snapshot snapshot)
    {
        snapshot = default;
        for (int attempt = 0; attempt < 3; attempt++)
        {
            long before = Volatile.Read(ref Revision);
            if (before == 0) return ReadResult.Missing;
            if ((before & 1) != 0) continue;
            var candidate = new Snapshot(before >> 1, (HostWorkerPhase)Phase,
                PhaseTicks, LastPublishedTicks, PublishReturnTicks, ProcessId, ThreadId);
            int version = Version;
            Thread.MemoryBarrier();
            if (before != Volatile.Read(ref Revision)) continue;
            if (version != FormatVersion || candidate.Sequence <= 0 || candidate.Ticks <= 0 ||
                candidate.LastPublishedTicks < 0 || candidate.LastPublishedTicks > candidate.PublishReturnTicks ||
                candidate.PublishReturnTicks > candidate.Ticks ||
                (candidate.LastPublishedTicks == 0) != (candidate.PublishReturnTicks == 0) ||
                candidate.ProcessId <= 0 || (OperatingSystem.IsWindows() && candidate.ThreadId == 0) ||
                candidate.Phase is < HostWorkerPhase.Started or > HostWorkerPhase.WorkerFaulted)
                return ReadResult.Invalid;
            snapshot = candidate;
            return ReadResult.Stable;
        }
        return ReadResult.Busy;
    }

    public void Dispose()
    {
        if (_slot == null) return;
        _slot = null;
        _view.SafeMemoryMappedViewHandle.ReleasePointer();
        _view.Dispose();
        _ownedMap?.Dispose();
    }

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();
}
