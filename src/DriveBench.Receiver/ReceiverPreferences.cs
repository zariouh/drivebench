using System.IO;
using System.Text.Json;

namespace DriveBench.Receiver;

internal sealed record RememberedConnection(bool Usb, string AdapterId, string? NetworkId, bool IPv6);
internal sealed record ReceiverPreferences(ReceiverTheme Theme, RememberedConnection? Connection)
{
    private static readonly string FilePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "DriveBench", "receiver-preferences.json");

    internal static ReceiverPreferences Load()
    {
        try
        {
            var file = new FileInfo(FilePath);
            if (file.Exists && file.Length <= 4096 && JsonSerializer.Deserialize<ReceiverPreferences>(File.ReadAllBytes(FilePath)) is { } value)
                return value with { Theme = Enum.IsDefined(value.Theme) ? value.Theme : ReceiverTheme.System };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        { }
        return new(ReceiverTheme.System, null);
    }

    internal void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        string temporary = FilePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temporary, JsonSerializer.SerializeToUtf8Bytes(this));
            File.Move(temporary, FilePath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }
}
