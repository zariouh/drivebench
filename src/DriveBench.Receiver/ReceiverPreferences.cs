using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DriveBench.Receiver;

internal sealed record RememberedConnection(bool Usb, string AdapterId, string? NetworkId, bool IPv6, bool Automatic = false);
internal sealed record ReceiverPreferences(ReceiverTheme Theme, RememberedConnection? Connection,
    RememberedConnection? LanConnection = null, RememberedConnection? UsbConnection = null)
{
    internal RememberedConnection? ForTransport(bool usb) => (usb ? UsbConnection : LanConnection) ??
        (Connection?.Usb == usb ? Connection : null);

    internal ReceiverPreferences Remember(RememberedConnection binding, bool manual) => this with
    {
        Connection = manual || Connection == null || Connection.Usb == binding.Usb ? binding : Connection,
        LanConnection = binding.Usb ? ForTransport(false) : binding,
        UsbConnection = binding.Usb ? binding : ForTransport(true)
    };

    private static readonly string FilePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "DriveBench", "receiver-preferences.json");

    internal static ReceiverPreferences Load(out ReceiverPreferences? persisted, string? path = null, ReceiverStartup? startup = null)
    {
        startup?.Mark(StartupPoint.PreferenceAccessStarted);
        path ??= FilePath;
        persisted = null;
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            long size = file.Length;
            if (size <= 4096)
            {
                Span<byte> data = stackalloc byte[(int)size];
                file.ReadExactly(data);
                startup?.Mark(StartupPoint.PreferenceBytesRead);
                if (JsonSerializer.Deserialize(data, ReceiverPreferencesJson.Default.ReceiverPreferences) is { } value)
                {
                    if (Enum.IsDefined(value.Theme)) persisted = value;
                    return persisted ?? value with { Theme = ReceiverTheme.System };
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        { }
        return new(ReceiverTheme.System, null);
    }

    internal bool SaveIfChanged(ref ReceiverPreferences? persisted, string? path = null)
    {
        path ??= FilePath;
        if (Equals(persisted) && File.Exists(path)) return false;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temporary, JsonSerializer.SerializeToUtf8Bytes(this, ReceiverPreferencesJson.Default.ReceiverPreferences));
            File.Move(temporary, path, overwrite: true);
            persisted = this;
            return true;
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }
}

[JsonSerializable(typeof(ReceiverPreferences))]
internal partial class ReceiverPreferencesJson : JsonSerializerContext;
