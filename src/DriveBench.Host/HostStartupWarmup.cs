#if DRIVEBENCH_HOST_WARMUP_EXPERIMENT
using System.Reflection;
using System.Runtime.CompilerServices;
using DriveBench.Core;

namespace DriveBench.Host;

/// <summary>Prepares the four methods observed on the first compact-recorded armed read.</summary>
internal static class HostStartupWarmup
{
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
