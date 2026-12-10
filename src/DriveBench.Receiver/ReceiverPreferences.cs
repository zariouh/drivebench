using System.IO;
using System.Text.Json;

namespace DriveBench.Receiver;

internal sealed record RememberedConnection(bool Usb, string AdapterId, string? NetworkId, bool IPv6);
internal sealed record ReceiverPreferences(ReceiverTheme Theme, RememberedConnection? Connection)
{
    private static readonly string FilePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "DriveBench", "receiver-preferences.json");

    internal static ReceiverPreferences Load(out ReceiverPreferences? persisted, string? path = null)
    {
        path ??= FilePath;
        persisted = null;
        try
        {
            var file = new FileInfo(path);
            if (file.Exists && file.Length <= 4096 && JsonSerializer.Deserialize<ReceiverPreferences>(File.ReadAllBytes(path)) is { } value)
            {
                if (Enum.IsDefined(value.Theme)) persisted = value;
                return persisted ?? value with { Theme = ReceiverTheme.System };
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
            File.WriteAllBytes(temporary, JsonSerializer.SerializeToUtf8Bytes(this));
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
