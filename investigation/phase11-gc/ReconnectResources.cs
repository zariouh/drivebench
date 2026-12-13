using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using DriveBench.Transport;

internal static class ReconnectResources
{
    internal static async Task Run(string executable)
    {
        bool inducedProbe = Environment.GetEnvironmentVariable("DRIVEBENCH_GC_POST_RETIRE_PROBE") == "1";
        var directory = Directory.CreateTempSubdirectory("DriveBench-resource-reconnect-");
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        try
        {
            using var protector = Aes.Create();
            byte[] Transform(byte[] bytes, bool decrypt)
            {
                using var operation = decrypt ? protector.CreateDecryptor() : protector.CreateEncryptor();
                return operation.TransformFinalBlock(bytes, 0, bytes.Length);
            }
            var slot = new OutputSlot();
            var trust = new TrustedDeviceStore(directory.FullName, bytes => Transform(bytes, false), bytes => Transform(bytes, true));
            await using var receiver = new RemoteReceiver(slot, trust);
            receiver.Start(IPAddress.Loopback, 0, 0);
            var invitation = receiver.OpenPairing(IPAddress.Loopback) ?? throw new IOException("Missing test invitation");
            string identity = "", secret = invitation.Text.Split("token=")[1];
            ulong previousSession = 0;
            using var current = Process.GetCurrentProcess();
            Console.WriteLine($"::notice title=Reconnect GC policy::server={System.Runtime.GCSettings.IsServerGC} mode={System.Runtime.GCSettings.LatencyMode}");
            for (int cycle = 0; cycle < 8; cycle++)
            {
                await using (var host = await HostProcess.Open(executable, receiver, budget.Token))
                {
                    await using var phone = await TestPhone.Connect(receiver, secret, resume: cycle > 0, persistent: true,
                        deviceId: identity, automatic: true);
                    if (phone.Armed || previousSession == phone.Session)
                        throw new InvalidOperationException("Reconnect must start a fresh disarmed session");
                    secret = phone.Credential;
                    identity = phone.DeviceId;
                    previousSession = phone.Session;
                    phone.AutoActivate = true;
                    await phone.Wait(() => phone.Armed && receiver.View.Armed, "fresh controller activation");
                    phone.Throttle = 16_000;
                    await phone.Wait(() => host.Connection.Status.Report.Throttle > 0, "current Host applied movement");
                    receiver.DisconnectPhone();
                    await phone.Wait(() => !receiver.View.Connected && host.Connection.CanArm, "released neutral on retiring Host");
                    await phone.Close();
                    await TestPhone.WaitForReceiverControlWorkers(receiver);
                    if (!receiver.TryPrepareOutputRecovery(() => slot.Replace(null)))
                        throw new IOException("Current output could not be detached safely");
                    await host.Retire();
                }
                if (cycle == 7) await Task.Delay(TimeSpan.FromSeconds(2), budget.Token);
                current.Refresh();
                var objectTypes = string.Join(',', WindowsSoakHandles.Count(current).OrderBy(pair => pair.Key)
                    .Select(pair => $"{pair.Key}:{pair.Value}"));
                var last = GC.GetGCMemoryInfo();
                string annotation = inducedProbe ? "" : $"::notice title=Retired reconnect cycle {cycle + 1}::";
                Console.WriteLine($"{annotation}managed_estimate={GC.GetTotalMemory(false)} heap_at_last_gc={last.HeapSizeBytes} committed_at_last_gc={last.TotalCommittedBytes} private={current.PrivateMemorySize64} handles={current.HandleCount} threads={current.Threads.Count} object_types={objectTypes} gc={GC.CollectionCount(0)}/{GC.CollectionCount(1)}/{GC.CollectionCount(2)}");
            }
        }
        finally { directory.Delete(recursive: true); }

        // Separate diagnostic probe after the listener, all phones and all Hosts
        // have retired. This intentionally does not simulate ordinary driving.
        if (inducedProbe)
        {
            using var local = Process.GetCurrentProcess();
            Snapshot("before induced post-retirement GC");
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: false);
            GC.WaitForPendingFinalizers();
            await Task.Delay(TimeSpan.FromMilliseconds(500));
            Snapshot("after induced post-retirement GC");
            void Snapshot(string phase)
            {
                local.Refresh();
                var types = WindowsSoakHandles.Count(local);
                Console.WriteLine($"::notice title={phase}::event={types.GetValueOrDefault("Event")} thread_handles={types.GetValueOrDefault("Thread")} handles={local.HandleCount} threads={local.Threads.Count} managed_estimate={GC.GetTotalMemory(false)} collections={GC.CollectionCount(0)}/{GC.CollectionCount(1)}/{GC.CollectionCount(2)}");
            }
        }
    }

    private sealed class HostProcess(HostConnection connection, Process process)
        : IAsyncDisposable
    {
        public HostConnection Connection => connection;

        public static async Task<HostProcess> Open(string executable, RemoteReceiver receiver, CancellationToken token)
        {
            var connection = new HostConnection();
            try
            {
                await connection.StartAsync(executable, false, token);
                receiver.InstallOutput(connection);
                await connection.WaitForStartupNeutralAsync(() => receiver.View.Armed, token);
                return new HostProcess(connection, Process.GetProcessById(connection.ProcessId!.Value));
            }
            catch
            {
                await connection.DisposeAsync();
                throw;
            }
        }

        public async Task Retire()
        {
            await connection.DisposeAsync();
            if (!process.HasExited) throw new IOException("Retired Host remained alive");
        }

        public async ValueTask DisposeAsync()
        {
            try { await connection.DisposeAsync(); }
            finally { process.Dispose(); }
        }
    }
}
