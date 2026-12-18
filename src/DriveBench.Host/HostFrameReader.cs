using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.CompilerServices;
using System.Runtime.Versioning;
using DriveBench.Core;

namespace DriveBench.Host;

internal static class HostFrameReader
{
    internal static async Task ReadAsync(Stream pipe, OutputLoop output, LatencyTrace latency,
        string pipeName, bool gameButtonSupported, CancellationToken token, HostProgressTrace? progress = null, bool digitalSupported = false)
    {
        var bytes = new byte[DigitalFrame.Size];
        var digital = new DigitalFrame();
        while (!token.IsCancellationRequested)
        {
            await pipe.ReadExactlyAsync(bytes.AsMemory(0, InputFrame.Size), token);
            bool extended = DigitalFrame.Extended(bytes.AsSpan(0, InputFrame.Size), gameButtonSupported && digitalSupported);
            if (extended) await pipe.ReadExactlyAsync(bytes.AsMemory(InputFrame.Size), token);
            token.ThrowIfCancellationRequested();
            Process(bytes, extended ? digital : null, output, latency, pipeName, gameButtonSupported, progress);
        }
    }

    // Prepare code only. Never admit a synthetic frame or touch live output state.
    internal static void PrepareExtendedReader()
    {
        try
        {
            RuntimeHelpers.PrepareMethod(typeof(DigitalFrame).GetMethod(nameof(DigitalFrame.Decode))!.MethodHandle);
            RuntimeHelpers.PrepareMethod(typeof(OutputLoop).GetMethod(nameof(OutputLoop.AcceptExtended),
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.MethodHandle);
            RuntimeHelpers.PrepareMethod(typeof(GameButtonPulse).GetMethod(nameof(GameButtonPulse.Apply))!.MethodHandle);
        }
        catch (NotSupportedException) { /* Use ordinary first-call compilation. */ }
    }

    [SupportedOSPlatform("windows")]
    internal static void ReadDedicated(PipeStream pipe, OutputLoop output, LatencyTrace latency,
        string pipeName, bool gameButtonSupported, CancellationToken token, HostProgressTrace? progress = null, bool digitalSupported = false)
    {
        latency.RecordWorker("ipc-reader");
        if (gameButtonSupported && digitalSupported) PrepareExtendedReader();
        using var reader = new NativePipeIo(pipe, token);
        var bytes = new byte[DigitalFrame.Size];
        var digital = new DigitalFrame();
        while (!token.IsCancellationRequested)
        {
            reader.ReadExactly(bytes.AsSpan(0, InputFrame.Size));
            bool extended = DigitalFrame.Extended(bytes.AsSpan(0, InputFrame.Size), gameButtonSupported && digitalSupported);
            if (extended) reader.ReadExactly(bytes.AsSpan(InputFrame.Size));
            token.ThrowIfCancellationRequested();
            Process(bytes, extended ? digital : null, output, latency, pipeName, gameButtonSupported, progress);
        }
    }

    private static void Process(byte[] bytes, DigitalFrame? digital, OutputLoop output, LatencyTrace latency,
        string pipeName, bool gameButtonSupported, HostProgressTrace? progress)
    {
        long frameAt = progress != null || latency.Compact ? Stopwatch.GetTimestamp() : 0;
        progress?.Mark(HostProgressTrace.Point.FrameRead, frameAt);
        long receivedUs = latency.Compact ? LatencyTrace.ToUs(frameAt) : latency.HasRoom ? LatencyTrace.NowUs : 0;
        var frame = digital == null ? InputFrame.Decode(bytes.AsSpan(0, InputFrame.Size)) : digital.Decode(bytes);
        if (frame.GameButtonCommand != GameButtonCommand.None && !gameButtonSupported)
            throw new InvalidDataException("Xbox Start/Menu commands require a matching Receiver");
        bool accepted = digital == null ? output.Accept(frame, frameAt) : output.AcceptExtended(frame, digital, frameAt);
        if (progress != null)
        {
            long processedAt = Stopwatch.GetTimestamp();
            progress.Mark(HostProgressTrace.Point.FrameProcessed, processedAt);
            progress.RecordFrame(frameAt, processedAt, frame.Epoch, frame.Sequence, frame.SentTicks,
                (accepted ? 1 : 0) | (frame.Armed ? 2 : 0));
        }
        if (receivedUs != 0 && frame.Armed)
        {
            if (latency.Compact && accepted) latency.NoteHostRead(frame.Sequence, receivedUs);
            latency.Add(new(LatencyTrace.Stage.HostRead, 0, frame.Sequence, pipeName, receivedUs,
                latency.Compact ? LatencyTrace.ToUs(frame.SentTicks) : 0, latency.Compact ? LatencyTrace.NowUs : 0, Flags: accepted ? 1 : 0));
        }
    }
}
