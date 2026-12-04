using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;

namespace DriveBench.Core;

/// <summary>Process-local settings for the Windows comparison launcher.</summary>
public static class WindowsExecutionProfile
{
    public const string HostTieringVariable = "DRIVEBENCH_HOST_TIERING";
    public const string FeedbackVariable = "DRIVEBENCH_FEEDBACK_MODE";
    public const string TieringVariable = "DOTNET_TieredCompilation";
    public static string Runtime => RuntimeInformation.FrameworkDescription;
    public static string ProcessTiering => Environment.GetEnvironmentVariable(TieringVariable)
        ?? Environment.GetEnvironmentVariable("COMPlus_TieredCompilation") ?? "default";
    public static string HostTiering => Environment.GetEnvironmentVariable(HostTieringVariable) switch
    {
        "default" => "default",
        "off" => "off",
        _ => "inherit"
    };
    public static bool DedicatedFeedback => Environment.GetEnvironmentVariable(FeedbackVariable) == "dedicated";
    public static string FeedbackMode => DedicatedFeedback ? "dedicated" : "async";
    public static string Source => Assembly.GetEntryAssembly()?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
        .InformationalVersion.Split('+').Last() ?? "unknown";

    public static void ConfigureHost(ProcessStartInfo start)
    {
        string profile = HostTiering;
        if (profile == "inherit") return;
        SetTiering(start, profile == "off");
    }

    internal static void SetTiering(ProcessStartInfo start, bool off)
    {
        start.Environment.Remove("COMPlus_TieredCompilation");
        start.Environment.Remove(TieringVariable);
        if (off) start.Environment[TieringVariable] = "0";
    }

    public static string Metadata(string process) =>
        $"process={process},runtime={Runtime},tiering-env={ProcessTiering},host-tiering={HostTiering}," +
        $"feedback={FeedbackMode},ipc={IpcExecution.Mode},source={Source}";
}
