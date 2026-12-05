using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;

namespace DriveBench.Core;

/// <summary>Windows execution policy and startup diagnostics.</summary>
public static class WindowsExecutionProfile
{
    public const string HostTieringVariable = "DRIVEBENCH_HOST_TIERING";
    public const string FeedbackVariable = "DRIVEBENCH_FEEDBACK_MODE";
    public const string TieringVariable = "DOTNET_TieredCompilation";
    public static string Runtime => RuntimeInformation.FrameworkDescription;
    private const string LegacyTieringVariable = "COMPlus_TieredCompilation";
    public static string ProcessTiering => ReadSwitch(TieringVariable);
#if DRIVEBENCH_EXECUTION_LAB
    public static string HostTiering => Environment.GetEnvironmentVariable(HostTieringVariable) switch
    {
        "default" => "default",
        "off" => "off",
        _ => "inherit"
    };
    public static bool DedicatedFeedback => Environment.GetEnvironmentVariable(FeedbackVariable) == "dedicated";
#else
    public const string HostTiering = "default";
    public static bool DedicatedFeedback => OperatingSystem.IsWindows() ||
        Environment.GetEnvironmentVariable(FeedbackVariable) == "dedicated";
#endif
    public static string FeedbackMode => DedicatedFeedback ? "dedicated" : "async";
    private static string Build => Assembly.GetEntryAssembly()?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
        .InformationalVersion ?? "unknown";
    public static string Source => Build.Contains('+') ? Build.Split('+').Last() : "unknown";

    public static void ConfigureHost(ProcessStartInfo start)
    {
#if DRIVEBENCH_EXECUTION_LAB
        string profile = HostTiering;
        if (profile == "inherit") return;
        SetTiering(start, profile == "off");
#else
        SetTiering(start, off: false);
#endif
    }

    internal static void SetTiering(ProcessStartInfo start, bool off)
    {
        start.Environment.Remove(LegacyTieringVariable);
        start.Environment.Remove(TieringVariable);
        if (off) start.Environment[TieringVariable] = "0";
    }

    public static string Metadata(string process, bool recording)
    {
        string configured = AppContext.GetData("System.Runtime.TieredCompilation")?.ToString() ?? "default";
        return $"process={process},build={Build},runtime={Runtime},tiering-config={configured}," +
            $"tiering-env={ProcessTiering},tiering-env-legacy={ReadSwitch(LegacyTieringVariable)},host-tiering={HostTiering}," +
            $"feedback={FeedbackMode},ipc={IpcExecution.Mode},diagnostics={(LatencyTrace.MinimalBuild ? "minimal" : "full")}," +
            $"recording={(recording ? "on" : "off")},source={Source}";
    }

    private static string ReadSwitch(string name) => Environment.GetEnvironmentVariable(name) switch
    {
        null or "" => "default",
        "0" => "0",
        "1" => "1",
        _ => "override-present"
    };
}
