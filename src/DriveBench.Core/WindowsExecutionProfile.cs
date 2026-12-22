using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;

namespace DriveBench.Core;

/// <summary>Windows execution policy and startup diagnostics.</summary>
public static class WindowsExecutionProfile
{
    public const string TieringVariable = "DOTNET_TieredCompilation";
    public static string Runtime => RuntimeInformation.FrameworkDescription;
    private const string LegacyTieringVariable = "COMPlus_TieredCompilation";
    public static string ProcessTiering => ReadSwitch(TieringVariable);
    public const string HostTiering = "default";
    public static bool DedicatedFeedback => OperatingSystem.IsWindows();
    public static string FeedbackMode => DedicatedFeedback ? "dedicated" : "async";
    private static string Build => Assembly.GetEntryAssembly()?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
        .InformationalVersion ?? "unknown";
    public static string Source => Build.Contains('+') ? Build.Split('+').Last() : "unknown";

    public static void ConfigureHost(ProcessStartInfo start)
    {
        start.Environment.Remove(LegacyTieringVariable);
        start.Environment.Remove(TieringVariable);
    }

    public static string Metadata(string process)
    {
        string configured = AppContext.GetData("System.Runtime.TieredCompilation")?.ToString() ?? "default";
        return $"process={process},build={Build},runtime={Runtime},tiering-config={configured}," +
            $"tiering-env={ProcessTiering},tiering-env-legacy={ReadSwitch(LegacyTieringVariable)},host-tiering={HostTiering}," +
            $"feedback={FeedbackMode},ipc={IpcExecution.Mode},source={Source}";

    }

    private static string ReadSwitch(string name) => Environment.GetEnvironmentVariable(name) switch
    {
        null or "" => "default",
        "0" => "0",
        "1" => "1",
        _ => "override-present"
    };
}
