using System.Diagnostics;
using System.IO;
using System.Windows;
using DriveBench.Core;

namespace DriveBench.Receiver;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        string profile = WindowsExecutionProfile.Metadata("receiver");
        Trace.WriteLine(profile);
        if (Environment.GetEnvironmentVariable(LatencyTrace.DirectoryVariable) is { Length: > 0 } directory)
        {
            try
            {
                Directory.CreateDirectory(directory);
                File.WriteAllText(Path.Combine(directory, "receiver-startup.txt"), profile + Environment.NewLine);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
            { Trace.WriteLine($"DriveBench startup profile export failed ({error.GetType().Name})"); }
        }
        base.OnStartup(e);
    }
}
