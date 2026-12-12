#if DRIVEBENCH_HOST_WARMUP_EXPERIMENT
using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using DriveBench.Core;

namespace DriveBench.Host;

/// <summary>Independent preparation probes for methods observed compiling on critical Host threads.</summary>
internal static class HostStartupWarmup
{
    private delegate bool ArmTimer(long deadline, long now, out int error);

    public static void PrepareMovementTimer()
    {
        using var timer = MovementWakeTimer.TryCreate();
        if (timer != null) ArmOnce(timer.Arm);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ArmOnce(ArmTimer arm)
    {
        long now = Stopwatch.GetTimestamp();
        _ = arm(now + Stopwatch.Frequency / 1000, now, out _);
    }

    public static void PrepareCompactReader()
    {
        var movement = typeof(OutputLoop).GetNestedType("MovementAdmission", BindingFlags.NonPublic)!;
        RuntimeHelpers.PrepareMethod(movement.GetConstructor([typeof(ulong), typeof(long), typeof(long), typeof(long)])!.MethodHandle);
        RuntimeHelpers.PrepareMethod(movement.GetProperty("Sequence")!.GetMethod!.MethodHandle);
        RuntimeHelpers.PrepareMethod(typeof(LatencyTrace).GetMethod(nameof(LatencyTrace.NoteHostRead))!.MethodHandle);
        RuntimeHelpers.PrepareMethod(typeof(LatencyTrace.Sample).GetConstructors().Single().MethodHandle);
    }
}
#endif
