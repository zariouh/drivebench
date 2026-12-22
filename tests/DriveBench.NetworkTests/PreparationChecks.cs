using DriveBench.Core;
using DriveBench.Transport;

internal static class PreparationChecks
{
    public static void Run()
    {
        using (var owner = new HostStatusMailbox(System.IO.MemoryMappedFiles.MemoryMappedFile.CreateNew(
            null, HostStatusMailbox.Size), ownsMap: true))
        {
            var preview = owner.TryCreatePreviewReader() ?? throw new Exception("Preview reader missing");
            using (preview)
            {
                if (preview.TryRead(out _)) throw new Exception("Unpublished preview");
                owner.Publish(new HostStatus(System.Diagnostics.Stopwatch.GetTimestamp(), 42, 7,
                    new(123, 0, 99), LeaseState.Armed, true, false));
                if (!preview.TryRead(out var previewFrame) || previewFrame.Report.Steering != 123)
                    throw new Exception("Preview snapshot mismatch");
            }
            if (!owner.TryRead(out _)) throw new Exception("Preview retired the primary view");
        }
        using (var cancel = new CancellationTokenSource())
        using (var wake = new HostConnection.EventWake(cancel.Token))
        {
            if (wake.Wait(0)) throw new Exception("Unexpected startup signal");
            wake.Set(); wake.Set();
            if (!wake.Wait(0) || wake.Wait(0)) throw new Exception("Event coalescing");
            var waiter = Task.Run(() => wake.Wait(1000));
            cancel.Cancel();
            if (!waiter.Result) throw new Exception("Cancellation wake");
        }
        const string reply = """{"phone2":42,"phone3":43,"command":"arm","request":7,"gyro":true,"epoch":9}""";
        byte[] utf8 = System.Text.Encoding.UTF8.GetBytes(reply);
        if (!ControlFraming.Reader.TryIdle(utf8,7,out var idle) ||
            idle != new ControlFraming.Reader.IdleReply(42,43,7,"arm") ||
            ControlFraming.Reader.TryIdle(utf8,6,out _) ||
            ControlFraming.Reader.TryIdle(System.Text.Encoding.UTF8.GetBytes(reply[..^1]+",\"command\":\"stop\"}"),7,out _))
            throw new Exception("Control reply compatibility");
        using var tls = new MemoryStream();
        tls.WriteByte(0); tls.WriteByte((byte)utf8.Length); tls.Write(utf8);
        var reader = new ControlFraming.Reader();
        void Parse(long last)
        {
            tls.Position=0;
            var value = reader.ReadAsync(tls,default,true,last).GetAwaiter().GetResult();
            if (last==7 ? reader.Idle!=idle : reader.Idle!=null || !value.GetProperty("gyro").GetBoolean())
                throw new Exception("Stale acknowledgement");
        }
        foreach (int last in new[]{6,7,6})
        {
            Parse(last);
            long before=GC.GetAllocatedBytesForCurrentThread();
            for (int i=0;i<64;i++) Parse(last);
            long allocated=GC.GetAllocatedBytesForCurrentThread()-before;
            Console.WriteLine($"acknowledged={last} reply bytes/call={allocated/64}");
            if (last==7 && allocated!=0) throw new Exception("Repeat allocation");
        }
        // Reproduce the first V4 -> V5 cancellation without a socket or live output.
        var key = new byte[32];
        var admission = new DigitalAdmission();
        var clock = new ClockModel();
        var menu = new RemoteGameButton();
        var v4 = new InputPacket(67, 1, 1, 900000, 900000, 1, 0, 0, 0, 0, 0, true);
        if (!clock.Observe(880000,880000,880000,880000) ||
            !InputPacket.TryDecode(v4.Encode(key), key, out var first) ||
            admission.Observe(first, v4.Encode(key), clock, 900000, true, true, menu) != null)
            throw new Exception("V4 baseline");
        var bytes = new byte[DigitalPacket.Size];
        (v4 with {Sequence=2}).Encode(key).AsSpan(0,72).CopyTo(bytes);
        bytes[4] = 5;
        bytes.AsSpan(74,2).Fill(255);
        bytes.AsSpan(80,28).Fill(255);
        Wire.Sign(bytes,key,164);
        if (!InputPacket.TryDecode(bytes,key,out var next) ||
            admission.Observe(next,bytes,clock,900000,true,true,menu) is not
                {Cancel:XboxButtons.All,Held:0,Pulses:0,Begins:0} ||
            admission.Observe(next,bytes,clock,900000,true,true,menu) != null)
            throw new Exception("First V5 cancellation or replay");
    }
}
