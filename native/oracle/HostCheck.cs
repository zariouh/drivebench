using DriveBench.Host;
using System.Diagnostics;

static class HostCheck
{
    public static async Task Run()
    {
        using var output = new OutputLoop(false) { TestClock = () => Stopwatch.Frequency };
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        Console.WriteLine(Stopwatch.Frequency);
        // Each input line contains one DBI1 frame. Freeze time across all reports.
        void Next()
        {
            var bytes = Convert.FromHexString(Console.ReadLine() ?? throw new EndOfStreamException());
            if (bytes.Length != (bytes[4] == 5 ? 176 : 40)) throw new InvalidDataException();
            using var stream = new MemoryStream(bytes);
            try { HostFrameReader.ReadAsync(stream, output, true, stop.Token, true).GetAwaiter().GetResult(); }
            catch (EndOfStreamException) when (stream.Position == stream.Length) { }
        }
        Next();
        var reports = new List<(short, byte, byte, int)>();
        await output.RunAsync(report => {
            reports.Add((report.Steering,report.Brake,report.Throttle,report.ButtonMask));
            if (reports.Count == 4) stop.Cancel();
            else Next();
        }, _ => true, false, stop.Token);
        Console.WriteLine(string.Join(" ",reports));
        if (!reports.SequenceEqual(new (short,byte,byte,int)[]{(0,0,0,0),(1234,0,255,4096),(1234,0,255,0),(0,0,0,0)}))
            throw new InvalidDataException("Output mismatch");
    }
}
