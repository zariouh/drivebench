using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using DriveBench.Transport;

internal static class DiscoveryChecks
{
    public static async Task Run()
    {
        string pin = new('a', 64);
        const string dnsHost = "TEST-PC";
        var first = ReceiverDiscovery.Describe(pin, "Laptop", 49174, dnsHost);
        var renamed = ReceiverDiscovery.Describe(pin, "New PC name", 49175, dnsHost);
        Check(first.Instance == renamed.Instance && first.Host == renamed.Host && renamed.Port == 49175,
            "rename and changed port preserve the certificate-derived identity");
        Check(first.Host == "TEST-PC.local" && first.Instance == $"DriveBench-{pin[..32]}._drivebench._tcp.local",
            "SRV uses the Windows hostname; service instance retains the certificate identity");
        var newHost = ReceiverDiscovery.Describe(pin, "Laptop", 49174, "RENAMED-PC.example.test");
        Check(newHost.Host == "RENAMED-PC.local" && newHost.Instance == first.Instance &&
            newHost.Values.SequenceEqual(first.Values), "host rename selects the current local name without changing trust");
        var restarted = ReceiverDiscovery.Describe(pin.ToUpperInvariant(), "Laptop", 49174, dnsHost);
        Check(restarted.Instance == first.Instance && restarted.Host == first.Host &&
            restarted.Values.SequenceEqual(first.Values), "receiver restart preserves instance, target and TXT for the same host and pin");
        Check(first.Instance != ReceiverDiscovery.Describe(new string('b', 64), "Laptop", 49174, dnsHost).Instance,
            "duplicate friendly names have independent service identities");
        Check(first.Keys.SequenceEqual(new[] { "id", "pv", "auth", "name" }) &&
            first.Values.SequenceEqual(new[] { pin, "1", "2", "Laptop" }),
            "only public identity, protocol, auth capability and name are advertised");
        var clean = ReceiverDiscovery.Describe(pin, "PC\n\u202e name" + new string('x', 200), 49174, dnsHost);
        Check(clean.Values[3].Length <= 48 && !clean.Values[3].Contains('\n') && !clean.Values[3].Contains('\u202e'),
            "names are bounded and remove control and bidi characters");
        foreach (var bad in new[] { ("bad", 49174), (pin, 0), (pin, 65536) })
        {
            bool rejected = false;
            try { ReceiverDiscovery.Describe(bad.Item1, "PC", bad.Item2, dnsHost); } catch (ArgumentException) { rejected = true; }
            Check(rejected, "invalid identity or endpoint is rejected");
        }
        bool invalidHostRejected = false;
        try { ReceiverDiscovery.Describe(pin, "PC", 49174, ""); } catch (ArgumentException) { invalidHostRejected = true; }
        Check(invalidHostRejected, "empty host name never becomes an SRV target");
        if (IntPtr.Size == 8)
        {
            Type request = typeof(ReceiverDiscovery).GetNestedType("Request", BindingFlags.NonPublic)!;
            Check(Marshal.SizeOf(request) == 48 && Marshal.OffsetOf(request, "Context").ToInt32() == 24 &&
                Marshal.OffsetOf(request, "UnicastEnabled").ToInt32() == 40, "Win64 DNS-SD request layout matches the native ABI");
        }
        var registered = new TaskCompletionSource<uint>(TaskCreationOptions.RunContinuationsAsynchronously);
        var stop = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var removed = new TaskCompletionSource<uint>(TaskCreationOptions.RunContinuationsAsynchronously);
        var removing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int ready = 0, removals = 0;
        var life = ReceiverDiscovery.RegistrationLifetime(() => registered.Task, stop.Task, () =>
        { removals++; removing.TrySetResult(); return removed.Task; }, () => ready++);
        stop.SetResult();
        Check(!life.IsCompleted && ready == 0 && removals == 0, "stop during pending registration retains ownership");
        registered.SetResult(0);
        await removing.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Check(ready == 1 && removals == 1 && !life.IsCompleted, "late registration is removed once and awaits removal callback");
        removed.SetResult(0); Check(await life == 0, "cleanup follows deregistration completion");
        ready = removals = 0;
        uint failed = await ReceiverDiscovery.RegistrationLifetime(() => Task.FromResult(5u), Task.CompletedTask,
            () => { removals++; return Task.FromResult(0u); }, () => ready++);
        Check(failed == 5 && ready == 0 && removals == 0, "failed registration never claims readiness or deregisters");
        if (!OperatingSystem.IsWindows())
        {
            var unsupported = new ReceiverDiscovery(IPAddress.Parse("192.168.1.8"), 49174, pin, "PC");
            await unsupported.StopAsync();
            Check(unsupported.Status.Contains("QR/manual"), "unsupported OS retains manual fallback without native calls");
        }
    }
    private static void Check(bool success, string name)
    { if (!success) throw new Exception("FAIL: " + name); Console.WriteLine("PASS " + name); }
}
