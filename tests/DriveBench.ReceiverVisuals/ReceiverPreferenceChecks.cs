using System.IO;
using DriveBench.Receiver;

internal static class ReceiverPreferenceChecks
{
    internal static void Run()
    {
        string directory = Path.Combine(Path.GetTempPath(), "DriveBench-prefs-" + Guid.NewGuid());
        string path = Path.Combine(directory, "receiver-preferences.json");
        try
        {
            var defaults = ReceiverPreferences.Load(out var persisted, path);
            Check(persisted == null && defaults.SaveIfChanged(ref persisted, path), "missing file did not save defaults");
            Check(!defaults.SaveIfChanged(ref persisted, path), "identical values rewrote preferences");
            var usb = defaults with { Connection = new(true, "test-adapter", null, true) };
            Check(usb.SaveIfChanged(ref persisted, path), "remembered USB did not persist");
            var read = ReceiverPreferences.Load(out persisted, path);
            Check(read == usb && !usb.SaveIfChanged(ref persisted, path), "saved USB did not round trip");
            var lan = usb with { Connection = new(false, "test-adapter", "other-network", false), Theme = ReceiverTheme.Light };
            Check(lan.SaveIfChanged(ref persisted, path), "transport and theme change did not persist");
            var waiting = lan with { PreferUsb = true };
            Check(!defaults.UseUsb && usb.UseUsb && !lan.UseUsb && waiting.SaveIfChanged(ref persisted, path) &&
                ReceiverPreferences.Load(out persisted, path) == waiting && waiting.UseUsb, "transport choice before tethering");
            File.Delete(path);
            Check(lan.SaveIfChanged(ref persisted, path), "deleted file was not repaired");
            File.WriteAllText(path, """{"Lan":{"FollowWifiAdapterId":"legacy","ManualAdapterId":"adapter"},"PreferUsb":true}""");
            var migrated = ReceiverPreferences.Load(out persisted, path);
            Check(migrated.UseUsb && migrated.Lan?.ManualAdapterId == "adapter", "legacy permission ignored");
            File.WriteAllText(path, "{invalid");
            read = ReceiverPreferences.Load(out persisted, path);
            Check(persisted == null && read.SaveIfChanged(ref persisted, path), "corrupt preferences were not repaired");
            Check(Directory.GetFiles(directory).Length == 1, "temporary files remained after successful commit");
            Console.WriteLine("PASS receiver preference equality, change, deletion, corruption and atomic replacement");
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
