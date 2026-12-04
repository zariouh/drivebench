using System.Diagnostics;
using System.Windows;
using DriveBench.Core;

namespace DriveBench.Receiver;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        Trace.WriteLine(WindowsExecutionProfile.Metadata("receiver"));
        base.OnStartup(e);
    }
}
