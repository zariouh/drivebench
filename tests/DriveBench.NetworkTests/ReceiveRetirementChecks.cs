using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using DriveBench.Transport;

internal static class ReceiveRetirementChecks
{
    internal static async Task Run()
    {
        // Hold the real worker threads in their final epilogues, after their callbacks
        // and socket work have stopped. Completion must also account for thread exit.
        using (var socket = Bind(IPAddress.Loopback))
        using (var exiting = new CountdownEvent(2))
        using (var release = new ManualResetEventSlim())
        {
            var worker = new ReceiveWorker(socket, (_, _, _) => { }, _ => { })
            {
                AfterWorkerCleanupForTest = () => { exiting.Signal(); release.Wait(); }
            };
            worker.Start();
            worker.Stop();
            bool signalledEarly;
            try
            {
                if (!exiting.Wait(TimeSpan.FromSeconds(2))) throw new TimeoutException("Workers did not reach their exit epilogues.");
                signalledEarly = worker.Completion.IsCompleted;
            }
            finally { release.Set(); }
            await Retired(worker);
            if (signalledEarly) throw new InvalidOperationException("UDP Completion was published while both worker threads were held alive.");
            Console.WriteLine("PASS UDP completion waits for both native worker threads to exit");
        }

        var elapsed = Stopwatch.StartNew();
        double maximumMs = 0;
        const int rounds = 600;
        for (int i = 0; i < rounds; i++)
        {
            var address = i % 2 == 0 ? IPAddress.Loopback : IPAddress.IPv6Loopback;
            using var socket = Bind(address);
            Exception? unexpectedFault = null;
            var worker = new ReceiveWorker(socket, (_, _, _) => { }, fault => unexpectedFault = fault);
            worker.Start();
            // Include both immediate stop and a receiver that has already handled a
            // datagram and is free to enter its next synchronous receive.
            if (i % 3 != 0)
            {
                using var sender = new UdpClient(address.AddressFamily);
                sender.Send(new byte[1], (IPEndPoint)socket.LocalEndPoint!);
                long until = Stopwatch.GetTimestamp() + Stopwatch.Frequency * 2;
                while (worker.Invalid == 0 && Stopwatch.GetTimestamp() < until) await Task.Delay(1);
                if (worker.Invalid == 0) throw new TimeoutException("UDP worker never handled the wake-up datagram.");
            }
            long start = Stopwatch.GetTimestamp();
            worker.Stop();
            await Retired(worker);
            maximumMs = Math.Max(maximumMs, Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            if (unexpectedFault != null) throw new IOException("Unexpected receive failure", unexpectedFault);
        }
        Console.WriteLine($"PASS UDP retirement cycles={rounds} IPv4={rounds/2} IPv6={rounds/2} elapsed_s={elapsed.Elapsed.TotalSeconds:F3} max_retirement_ms={maximumMs:F3}");
    }

    private static Socket Bind(IPAddress address)
    {
        var socket = new Socket(address.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
        socket.Bind(new IPEndPoint(address, 0));
        return socket;
    }

    private static async Task Retired(ReceiveWorker worker)
    {
        await worker.Completion.WaitAsync(TimeSpan.FromSeconds(2));
        if (worker.ReaderAlive || worker.ConsumerAlive)
            throw new InvalidOperationException("UDP completion left a native worker thread alive.");
    }
}
