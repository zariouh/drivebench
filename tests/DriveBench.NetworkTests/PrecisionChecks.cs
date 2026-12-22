#if DB11
using DriveBench.Core;
using DriveBench.Transport;
using Stage = DriveBench.Core.LatencyTrace.Stage;

internal static class PrecisionChecks
{
    public static void Run()
    {
#if DB11_IMMEDIATE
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
#endif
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
        var prefix = new InjectionRecording("test", 2);
        prefix.Record(new(Stage.Bridge, 9, 12, "pipe-a",11,12,13,14,15,16,17,18));
        prefix.Record(new(Stage.Bridge, 9, 13, "pipe-b",21,22,23,24,25,26,27,28));
        var mapped = new StringWriter();
        prefix.Write(mapped);
        if (!mapped.ToString().Contains("db11,Bridge,9,12,pipe-a,11,12,13,14,15,16,17,18") ||
            !mapped.ToString().Contains("db11,Bridge,9,13,pipe-b,21,22,23,24,25,26,27,28"))
            throw new Exception("Mapped prefix");
        var trace = new InjectionRecording("test", 2);
        trace.Record(new(Stage.Empty, 8, 1, null, 100));
        trace.Record(new(Stage.Receiver, 8, 1, null, 200));
        trace.Record(new(Stage.Empty, 8, 2, null, 101));
        trace.Record(new(Stage.Receiver, 8, 2, null, 18000, 18001, 18002, 35000, 35001));
        trace.Record(new(Stage.HostSubmit, 1, 777, "p", 36000));
        trace.Record(new(Stage.HostCompleted, 0, 777, "p", 36000, 36001, 36002, 35999, 0, 11000));
        trace.Record(new(Stage.ClockExchange, 8, 3, null, 5, 6, 7, 8));
        trace.Record(new(Stage.IngressDrop,8,18,null,19000,17,1,1,96));
        var output = new StringWriter();
        trace.Write(output);
        foreach (string expected in new[] { "db11-coverage,8,2", "db11-tail-coverage,6,6",
            "db11-tail,IngressDrop,8,18,,19000,17,1,1,96",
            "db11-tail,Phone,8,2", "db11-tail,Receiver,8,2,,18000,18001,18002,35000,35001,0,0,0,200",
            "db11-tail,HostSubmit,1,777,p", "db11-tail,HostCompleted,0,777,p", "db11-tail,ClockExchange,8,3" })
            if (!output.ToString().Contains(expected)) throw new Exception(expected);

        using (var map=HostRecording.Fixture())
        {
            map.Store(0,new(Stage.HostRead,0,777,"fixture",100,101,102,Flags:1),0);
            map.Store(HostRecording.Capacity,new(Stage.HostCompleted,0,777,"fixture",200),99);
            map.Seal(1,1);
            var text=new StringWriter();
            if (!map.Expand(text) || !text.ToString().Contains("db11,HostRead,0,777,fixture,100,101,102,0,0,0,0,1") ||
                !text.ToString().Contains("db11-tail,HostCompleted,0,777,fixture,200,0,0,0,0,0,0,0,99"))
                throw new Exception("Binary handoff");
            map.Seal(2,1);
            if (map.Expand(TextWriter.Null)) throw new Exception("Unwritten slot reported complete");
        }
#if DB11_IMMEDIATE
        var filtered = new Retention(1000000) { Active = 100 };
        var pairs = new Switches(filtered, 1000000);
        pairs.Out(3,new(200,1,42,1,289),2);
        pairs.In(3,new(300,2,42,2,0));
        pairs.Out(3,new(400,1,42,2,1286),2);
        pairs.Ready(3,new(800,3,42,2,0));
        pairs.In(3,new(1000,2,42,1,0));
        if (pairs.WriterOut!=2 || pairs.WriterReady!=1 || pairs.WriterYield!=1) throw new Exception("Filtered yields");
        if (filtered.Saved(4)!=3 || filtered.Lanes[4][1].Time!=800 ||
            filtered.Lanes[4][2].C != (1<<16)+2) throw new Exception("Switch compaction");

        pairs.Out(8,new(1100,1,35,1,1280),2,true);
        pairs.In(8,new(1120,2,35,1,0));
        if (filtered.Saved(4)!=5) throw new Exception("Short GC switch lost");
        pairs.Out(3,new(41000000,1,42,1,1286),2);
        pairs.Ready(3,new(41001950,3,42,1,0));
        pairs.In(3,new(41002000,2,42,1,0));
        pairs.Out(3,new(42000000,1,42,1,1286),2);
        pairs.Ready(3,new(42001000,3,42,1,0));
        pairs.In(3,new(42002000,2,42,1,0));
        pairs.Out(1,new(44000000,1,43,1,1286),2);
        pairs.In(1,new(44028000,2,43,1,0));
        if (filtered.Saved(5)!=5 || filtered.Lanes[5][4].Time!=44028000 ||
            filtered.Lanes.Sum(l=>l.Length)*24+240>8_000_000) throw new Exception("Late capture");
        filtered.Counts[5] = filtered.Lanes[5].Length*3/4;
        pairs.Out(1,new(44100000,1,43,1,1286),2);
        pairs.In(1,new(44102000,2,43,1,0));
        if (pairs.Shed!=1) throw new Exception("No late reserve");
        var retained = new Retention(1000) { Active=100 };
        retained.Add(new Record(101,1,42,0,0));
        for (int i=0;i<120000;i++) retained.Add(new Record(9100,1,2,3,4));
        retained.Add(new Record(8100,4,180,0,0));
        retained.Add(new Record(45100,4,180,0,0));
        retained.Add(new Record(8099,7,1,2,3));
        if (retained.Saved(4)!=1 || retained.Lanes[4][0].A!=42 || retained.Saved(1)!=1 || retained.Saved(2)!=1 ||
            retained.Saved(5)>=retained.Counts[5]) throw new Exception("Retention boundaries");
#endif
        var folder=Directory.CreateTempSubdirectory("DB11-");
        try
        {
            if (InterruptionWindow.FreezePreview(true,folder.FullName)) throw new Exception("Live default");
            File.WriteAllText(Path.Combine(folder.FullName,"DB11-FROZEN"),"");
            if (!InterruptionWindow.FreezePreview(true,folder.FullName) ||
                InterruptionWindow.FreezePreview(false,folder.FullName)) throw new Exception("Receiver-only freeze");
            string summary=Path.Combine(folder.FullName,"drivebench-latency-host-42-test.csv");
            File.WriteAllText(summary,"drivebench-latency-minimal-v1,host\ndb11-handoff,v1\n");
            var ready=HostRecording.Fixture(42);
            ready.Store(0,new(Stage.HostRead,0,12,"fixture",13),0);
            ready.Seal(1,0);
            var interrupted=HostRecording.Fixture(43);
            interrupted.Store(0,new(Stage.HostSubmit,0,13,"fixture",14),0);
            HostRecording.FinalizeAll(folder.FullName);
            if (!File.ReadAllText(summary).Contains("db11-coverage,1,1") ||
                !File.ReadAllText(Directory.GetFiles(folder.FullName,"*.partial").Single()).Contains("db11-coverage,-1,1"))
                throw new Exception("Retirement or forced-exit recovery failed");
        }
        finally { folder.Delete(true); }
        var window = new InterruptionWindow(true, manual: true);
        if (window.Due(16_000_000)) throw new Exception("Preactivation");
        window.Prepared(1234,InterruptionWindow.GcStamp.Now()); window.Connecting(); window.WriterMode("event");
        window.Ipc("ignored",100);
        window.Activate(200);
        window.Ipc("select",201,2351,2206);
        window.Activate(201);
        using (window.Measure("fixture")) GC.KeepAlive(new byte[128]);
        if (window.Due(45_000_199) || !window.Due(45_000_200)) throw new Exception("Deadline");
        window.Stop();
        window.Stop();
        window.Activate(300);
        window.Ipc("ignored",301);
        var saved = new StringWriter();
        window.Write(saved);
        foreach (var field in new[]{"db11-cost,setup,","db11-duration,45000000","db11-wake,event","db11-prepared,1234","db11-phase,0,","db11-phase,1,","db11-phase,2,","db11-phase,3,"})
            if (!saved.ToString().Contains(field)) throw new Exception(field);
        if (!saved.ToString().Contains("db11-ipc-coverage,1,1") ||
            !saved.ToString().Contains("db11-ipc,select,201,") ||
            !saved.ToString().Contains(",2351,2206")) throw new Exception("IPC attribution");
        if (!saved.ToString().Contains("db11-preview,live")) throw new Exception("Preview metadata");
        if (!saved.ToString().Contains("db11-alloc,fixture,") || window.Running || !saved.ToString().Contains("db11-window,counters,200,")) throw new Exception("Cleanup");
        foreach (int size in new[] { -1, 9_000_000, 47, 48 })
        {
            try
            {
                using var pipe = new MemoryStream(BitConverter.GetBytes(size));
                InterruptionWindow.ReadEvents(pipe, default).GetAwaiter().GetResult();
                throw new Exception("Invalid collector response accepted");
            }
            catch (InvalidDataException) when (size != 48) { }
            catch (EndOfStreamException) when (size == 48) { }
        }
        var frame = new byte[52];
        BitConverter.TryWriteBytes(frame, 48);
        BitConverter.TryWriteBytes(frame.AsSpan(36), -1);
        if (InterruptionWindow.ReadEvents(new MemoryStream(frame), default).GetAwaiter().GetResult().Length != 48)
            throw new Exception("Valid helper response lost");
        using var symbols = new MemoryStream();
        using var writer = new BinaryWriter(symbols);
        writer.Write(1);
        writer.Write(1);
        writer.Write(4);
        writer.Write("A,B\n"u8);
        symbols.Position = 0;
        if (InterruptionWindow.ReadSymbols(symbols,default).GetAwaiter().GetResult().Single() != "A_B_")
            throw new Exception("Unsafe symbol export");
        foreach (int invalid in new[] {-1,513})
        {
            try
            {
                InterruptionWindow.ReadSymbols(new MemoryStream(BitConverter.GetBytes(invalid)),default)
                    .GetAwaiter().GetResult();
                throw new Exception("Accepted oversized symbol table");
            }
            catch (InvalidDataException) { }
        }
        var early = new InterruptionWindow(false, manual: true);
        early.Stop();
        early.Activate(100);
        if (early.Running || early.Due(20_000_000)) throw new Exception("Early stop");
    }
}
#endif
