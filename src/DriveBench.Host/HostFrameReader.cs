using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.Versioning;
using DriveBench.Core;

namespace DriveBench.Host;

internal static class HostFrameReader
{
#if DRIVEBENCH_IPC_BOUNDARIES
    private static IpcBoundaryTrace.Lane? Open(string pipeName) => IpcBoundaryTrace.Open("read",
        "frame,epoch,accepted,read_start,api,pending,wait_return,io_done,read_done,decode_done,admit_attempt,admit_enter,published,process_done,calls,pending_calls,wait_ticks", pipeName);
#endif

    internal static async Task ReadAsync(Stream pipe, OutputLoop output, LatencyTrace latency,
        string pipeName, bool gameButtonSupported, CancellationToken token, HostProgressTrace? progress = null)
    {
        var bytes = new byte[InputFrame.Size];
#if DRIVEBENCH_IPC_BOUNDARIES
        var trace = Open(pipeName);
#endif
        while (!token.IsCancellationRequested)
        {
#if DRIVEBENCH_IPC_BOUNDARIES
            long started = trace == null ? 0 : Stopwatch.GetTimestamp();
#endif
            await pipe.ReadExactlyAsync(bytes, token);
            token.ThrowIfCancellationRequested();
            Process(bytes, output, latency, pipeName, gameButtonSupported, progress
#if DRIVEBENCH_IPC_BOUNDARIES
                , trace, started, default
#endif
            );
        }
    }

    [SupportedOSPlatform("windows")]
    internal static void ReadDedicated(PipeStream pipe, OutputLoop output, LatencyTrace latency,
        string pipeName, bool gameButtonSupported, CancellationToken token, HostProgressTrace? progress = null)
    {
        latency.RecordWorker("ipc-reader");
        using var reader = new NativePipeIo(pipe, token);
        var bytes = new byte[InputFrame.Size];
#if DRIVEBENCH_IPC_BOUNDARIES
        var trace = Open(pipeName);
#endif
        while (!token.IsCancellationRequested)
        {
#if DRIVEBENCH_IPC_BOUNDARIES
            long started = trace == null ? 0 : Stopwatch.GetTimestamp();
            var transfer = new IpcBoundaryTrace.NativeTransfer(trace != null);
            reader.ReadExactly(bytes, ref transfer);
#else
            reader.ReadExactly(bytes);
#endif
            token.ThrowIfCancellationRequested();
            Process(bytes, output, latency, pipeName, gameButtonSupported, progress
#if DRIVEBENCH_IPC_BOUNDARIES
                , trace, started, transfer
#endif
            );
        }
    }

    private static void Process(byte[] bytes, OutputLoop output, LatencyTrace latency,
        string pipeName, bool gameButtonSupported, HostProgressTrace? progress
#if DRIVEBENCH_IPC_BOUNDARIES
        , IpcBoundaryTrace.Lane? trace, long started, IpcBoundaryTrace.NativeTransfer transfer
#endif
    )
    {
        long frameAt = progress != null || latency.Compact ? Stopwatch.GetTimestamp() : 0;
        progress?.Mark(HostProgressTrace.Point.FrameRead, frameAt);
        long receivedUs = latency.Compact ? LatencyTrace.ToUs(frameAt) : latency.HasRoom ? LatencyTrace.NowUs : 0;
#if DRIVEBENCH_IPC_BOUNDARIES
        long readDone = trace != null ? (frameAt != 0 ? frameAt : Stopwatch.GetTimestamp()) : 0;
#endif
        var frame = InputFrame.Decode(bytes);
#if DRIVEBENCH_IPC_BOUNDARIES
        long decoded = trace != null ? Stopwatch.GetTimestamp() : 0;
#endif
        if (frame.GameButtonCommand != GameButtonCommand.None && !gameButtonSupported)
            throw new InvalidDataException("Xbox Start/Menu commands require a matching Receiver");
#if DRIVEBENCH_IPC_BOUNDARIES
        var admission = new IpcBoundaryTrace.Admission(trace != null);
        bool accepted = output.Accept(frame, frameAt, ref admission);
#else
        bool accepted = output.Accept(frame, frameAt);
#endif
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
#if DRIVEBENCH_IPC_BOUNDARIES
        trace?.Add([unchecked((long)frame.Sequence), frame.Epoch, accepted ? 1 : 0,
            started, transfer.FirstApi, transfer.FirstPending, transfer.LastWaitReturn, transfer.LastCompletion,
            readDone, decoded, admission.Attempt, admission.Entered, admission.Published, Stopwatch.GetTimestamp(),
            transfer.Calls, transfer.PendingCalls, transfer.PendingWaitTicks]);
#endif
    }
}
