using System.IO.Compression;
namespace DriveBench.Transport;

public sealed partial class NativeReceiver
{
    public static string RecordingsFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DriveBench", "Recordings");
    private string? capturePath;
    internal string? CapturePath { get { lock(gate) return capturePath; } }
    internal Task<string?> Export { get; private set; } = Task.FromResult<string?>(null);
    public bool CanRecord { get { lock(gate) return !stopping && !view.Connected && Export.IsCompleted; } }
    public bool Recording { get { lock(gate) return capturePath!=null; } }
    public string RecordingStatus
    {
        get { lock(gate) {
            if (capturePath!=null) return view.Connected ? "Recording packet timing. Disconnect to save." : "Recording enabled for the next connection.";
            if (!Export.IsCompleted) return "Saving recording…";
            if (Export.IsFaulted) return "Recording incomplete. Check the recordings folder.";
            if (Export.Result!=null) return "Saved "+Path.GetFileName(Export.Result);
            return "Start before connecting. Disconnect to save a timing ZIP.";
        }}
    }
    public bool BeginRecording() => BeginRecording(RecordingsFolder);
    internal bool BeginRecording(string folder)
    {
        Directory.CreateDirectory(folder);
        lock(gate){
            if(native==null || stopping || view.Connected || capturePath!=null || !Export.IsCompleted) return false;
            capturePath=Path.Combine(folder,$"DriveBench-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}");
            return true;
        }
    }
    public void StopRecording()
    {
        lock(gate){
            if(capturePath==null)return;
            if(view.Connected) Withdraw();
            else capturePath=null;
        }
    }
    private void FinishRecording(bool saved)
    {
        if(capturePath is not string path || !view.Connected)return;
        capturePath=null;
        Export=Task.Run<string?>(() => {
            if(!saved)throw new IOException("Incomplete native recording");
            string zip=path+"-DB11.zip";
            using(var file=new FileStream(zip+".partial",FileMode.CreateNew,FileAccess.Write))
            using(var archive=new ZipArchive(file,ZipArchiveMode.Create)){
                foreach(var role in new[]{"receiver","host"}){
                    string name=$"drivebench-latency-{role}-minimal.csv";
                    archive.CreateEntryFromFile(Path.Combine(path,name),name,CompressionLevel.Fastest);
                }
            }
            File.Move(zip+".partial",zip);
            try {
                foreach(var role in new[]{"receiver","host"})
                    File.Delete(Path.Combine(path,$"drivebench-latency-{role}-minimal.csv"));
                Directory.Delete(path);
            } catch(Exception ex) when(ex is IOException or UnauthorizedAccessException) { }
            return zip;
        });
    }
}
