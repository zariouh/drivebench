using System.IO.MemoryMappedFiles;
using System.Runtime.Versioning;

namespace DriveBench.Core;

/// <summary>One output writer commits completed reports. Each reader owns its view and scratch buffer.</summary>
public sealed class HostStatusMailbox : IDisposable
{
    internal const int Size = 8 + HostStatus.Size + ControllerVerification.Size;
    private readonly MemoryMappedFile? _ownedMap;
    private readonly MemoryMappedViewAccessor _view;
    private readonly byte[] _bytes = new byte[HostStatus.Size + ControllerVerification.Size];
    private int _version;

    internal HostStatusMailbox(MemoryMappedFile map, bool ownsMap, bool readOnly = false)
    {
        _view = map.CreateViewAccessor(0, Size, readOnly ? MemoryMappedFileAccess.Read : MemoryMappedFileAccess.ReadWrite);
        _ownedMap = ownsMap ? map : null;
    }

    public static HostStatusMailbox? TryOpen(string instance, bool supervisor)
    {
        if (!OperatingSystem.IsWindows() || !Environment.Is64BitProcess) return null;
        try { return OpenWindows(instance, supervisor); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException)
        { return null; }
    }

    [SupportedOSPlatform("windows")]
    private static HostStatusMailbox OpenWindows(string instance, bool supervisor)
    {
        // An older peer uses the unchanged 40-byte status frame on the pipe.
        string name = "Local\\" + instance + "-completed-status-v2";
        var map = supervisor ? MemoryMappedFile.CreateNew(name, Size)
            : MemoryMappedFile.OpenExisting(name, MemoryMappedFileRights.ReadWrite);
        try { return new(map, ownsMap: true); }
        catch { map.Dispose(); throw; }
    }

    public HostStatusMailbox? CreateReader() => _ownedMap is { } map ? new(map, ownsMap: false, readOnly: true) : null;

    public HostStatusMailbox? TryCreatePreviewReader()
    {
        // Optional visualization must not prevent controller initialization. An
        // unavailable view uses the existing age/epoch-checked status fallback.
        try { return CreateReader(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
            or NotSupportedException or System.Security.SecurityException) { return null; }
    }

    public void Publish(HostStatus status)
    {
        status.Encode(_bytes.AsSpan(0, HostStatus.Size));
        status.Verification.Encode(_bytes.AsSpan(HostStatus.Size));
        int next = unchecked(_version + 2);
        if (next == 0) next = 2;
        // An odd revision marks an incomplete copy. Only an even stable revision is readable.
        _view.Write(0, next - 1);
        Thread.MemoryBarrier();
        _view.WriteArray(8, _bytes, 0, _bytes.Length);
        Thread.MemoryBarrier();
        _view.Write(0, next);
        _version = next;
    }

    public enum ReadOutcome { Unavailable, Stable, Busy, Invalid }

    public bool TryRead(out HostStatus status) => TryRead(out status, out _);

    public bool TryRead(out HostStatus status, out ReadOutcome outcome)
    {
        status = default;
        outcome = ReadOutcome.Unavailable;
        for (int attempt = 0; attempt < 3; attempt++)
        {
            int before = _view.ReadInt32(0);
            if (before == 0) continue;
            outcome = ReadOutcome.Busy;
            if ((before & 1) != 0) continue;
            Thread.MemoryBarrier();
            _view.ReadArray(8, _bytes, 0, _bytes.Length);
            Thread.MemoryBarrier();
            if (_view.ReadInt32(0) != before) continue;
            outcome = ReadOutcome.Invalid;
            try
            {
                status = HostStatus.Decode(_bytes.AsSpan(0, HostStatus.Size)) with
                {
                    Verification = ControllerVerification.Decode(_bytes.AsSpan(HostStatus.Size))
                };
            }
            catch (InvalidDataException) { return false; }
            if (status.CompletedTicks <= 0 || status.Report.Steering == short.MinValue) return false;
            outcome = ReadOutcome.Stable;
            return true;
        }
        return false;
    }

    public void Dispose() { _view.Dispose(); _ownedMap?.Dispose(); }
}
