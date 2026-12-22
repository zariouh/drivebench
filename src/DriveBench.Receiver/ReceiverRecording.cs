using System.Diagnostics;
using System.IO;
using DriveBench.Core;

namespace DriveBench.Receiver;

internal sealed record ReceiverRecording(string? ActiveDirectory, string? SavedDirectory, string? StartupNotice)
{
    private const string RestartVariable = "DRIVEBENCH_RECORDING_RESTART";
    private const string SavedVariable = "DRIVEBENCH_RECORDING_SAVED";
    private const string ResultVariable = "DRIVEBENCH_RECORDING_RESULT";
    internal static string Root => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DriveBench", "recordings");

    internal readonly record struct Startup(string? Directory, string? Saved, string? Result, bool IsRestart);
    internal static Startup ReadStartup()
    {
        var startup = new Startup(Environment.GetEnvironmentVariable(LatencyTrace.DirectoryVariable),
            Consume(SavedVariable), Consume(ResultVariable), Consume(RestartVariable) == "1");
        return startup.IsRestart ? startup : startup with { Saved = null, Result = null };

        static string? Consume(string name)
        {
            string? value = Environment.GetEnvironmentVariable(name);
            Environment.SetEnvironmentVariable(name, null);
            return value;
        }
    }

    internal static ReceiverRecording Open(Startup startup)
    {
        if (string.IsNullOrWhiteSpace(startup.Directory)) return new(null, startup.Saved, startup.Result);
        try
        {
            string directory = Path.GetFullPath(startup.Directory);
            Directory.CreateDirectory(directory);
            File.WriteAllText(Path.Combine(directory, "receiver-startup.txt"),
                WindowsExecutionProfile.Metadata("receiver", true) + Environment.NewLine);
            Environment.SetEnvironmentVariable(LatencyTrace.DirectoryVariable, directory);
            return new(directory, null, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            Environment.SetEnvironmentVariable(LatencyTrace.DirectoryVariable, null);
            return new(null, null, "Recording couldn’t start. Receiver opened with recording off. Check that the destination is writable.");
        }
    }

    internal static string CreateDestination() => Directory.CreateDirectory(Path.Combine(Root,
        $"DriveBench-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}")).FullName;

    internal static ProcessStartInfo CreateRelaunch(string? destination, string? savedDirectory, string? result)
    {
        string executable = Path.Combine(AppContext.BaseDirectory, "DriveBench.Receiver.exe");
        if (!File.Exists(executable)) throw new FileNotFoundException("Receiver executable is missing.", executable);
        var start = new ProcessStartInfo(executable) { UseShellExecute = false, WorkingDirectory = AppContext.BaseDirectory };
        start.Environment.Remove("DOTNET_TieredCompilation");
        start.Environment.Remove("COMPlus_TieredCompilation");
        start.Environment.Remove("DOTNET_DefaultDiagnosticPortSuspend");
        start.Environment[RestartVariable] = "1";
        start.Environment.Remove(LatencyTrace.DirectoryVariable);
        if (destination != null) start.Environment[LatencyTrace.DirectoryVariable] = destination;
        if (savedDirectory != null) start.Environment[SavedVariable] = savedDirectory;
        if (result != null) start.Environment[ResultVariable] = result;
        return start;
    }

#if DB11
    internal static void Bundle(string directory)
    {
        HostRecording.FinalizeAll(directory);
        string path = Path.Combine(directory, "DB11.zip");
        using (var stream = new FileStream(path + ".partial", FileMode.CreateNew, FileAccess.Write))
        using (var zip = new System.IO.Compression.ZipArchive(stream, System.IO.Compression.ZipArchiveMode.Create))
        {
            var manifest = new List<object>();
            foreach (var file in Directory.EnumerateFiles(directory, "drivebench-latency-*.csv*"))
            {
                if (!file.EndsWith(".csv") && !file.EndsWith(".partial")) continue;
                if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0) continue;
                using var input = File.OpenRead(file);
                using var output = zip.CreateEntry(Path.GetFileName(file), System.IO.Compression.CompressionLevel.Fastest).Open();
                input.CopyTo(output);
                input.Position = 0;
                manifest.Add(new { file=Path.GetFileName(file), bytes=input.Length, partial=file.EndsWith(".partial"),
                    sha256=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(input)) });
            }
            using var info = zip.CreateEntry("integrity.json").Open();
            System.Text.Json.JsonSerializer.Serialize(info, manifest);
        }
        File.Move(path + ".partial", path);
    }
#endif

    internal static string DescribeExport(string directory, int receiverProcess, int hostCount, bool connectionStarted, bool cleanupErrors)
    {
        try
        {
            bool receiver = Directory.EnumerateFiles(directory, $"drivebench-latency-receiver-{receiverProcess}-*.csv").Any();
            int hosts = Directory.EnumerateFiles(directory, "drivebench-latency-host-*.csv").Count();
            if (cleanupErrors || connectionStarted && !receiver || hosts < hostCount ||
                Directory.EnumerateFiles(directory, "*.partial").Any())
                return "Recording export may be incomplete. Open the folder to see which files were saved.";
            return connectionStarted ? "Recording stopped. Compact timing files were saved." :
                "Recording stopped before a connection was prepared. There is no gameplay timing to export.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { return "Receiver couldn’t verify the saved recording files. Check the folder for available evidence."; }
    }
}
