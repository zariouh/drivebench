using System.Diagnostics;
using System.IO;
using System.Windows;
using DriveBench.Core;

namespace DriveBench.Receiver;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        string? directory = Environment.GetEnvironmentVariable(LatencyTrace.DirectoryVariable);
        bool recording = !string.IsNullOrWhiteSpace(directory);
        string profile = WindowsExecutionProfile.Metadata("receiver", recording);
        Trace.WriteLine(profile);
        if (recording)
        {
            try
            {
                Directory.CreateDirectory(directory!);
                File.WriteAllText(Path.Combine(directory!, "receiver-startup.txt"), profile + Environment.NewLine);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
            { Trace.WriteLine($"DriveBench startup profile export failed ({error.GetType().Name})"); }
        }
        base.OnStartup(e);
    }
}
