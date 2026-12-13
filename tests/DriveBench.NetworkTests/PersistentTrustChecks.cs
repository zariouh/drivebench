using System.Net;
using System.Net.Security;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Authentication;
using System.Text;
using DriveBench.Transport;

internal static class PersistentTrustChecks
{
    public static async Task RunUsb()
    {
        await using (var wifi = new RemoteReceiver(new FakeOutput()))
        {
            wifi.Start(IPAddress.Loopback, 0, 0);
            await RejectTransport(wifi, Wire.Token(), usb: true);
        }
        var scoped = new UsbReceiverBinding("test", "USB", 35, IPAddress.Parse("fe80::2%35"), 64);
        Check(scoped.Allows(IPAddress.Parse("fe80::3%35")) &&
            !scoped.Allows(IPAddress.Parse("fe80::3%36")) &&
            !scoped.Allows(IPAddress.Parse("2001:db8::3%35")),
            "USB IPv6 requires a link-local peer on the selected interface");
        await using (var ipv6 = new RemoteReceiver(new FakeOutput()))
        {
            ipv6.Start(IPAddress.IPv6Loopback, 0, 0);
            string token = ipv6.OpenPairing(IPAddress.IPv6Loopback)!.Value.Text.Split("token=")[1];
            await using var phone = await TestPhone.Connect(ipv6, token, false, automatic: true, target: IPAddress.IPv6Loopback);
            phone.AutoActivate = true;
            await phone.Wait(() => ipv6.View.Armed && phone.NeutralFeedback, "real IPv6 TLS, UDP admission and feedback");
            Console.WriteLine("PASS IPv6 Receiver socket path");
        }
        if (!OperatingSystem.IsWindows())
        {
            Console.WriteLine("Wired socket configuration and USB lifecycle exercise require Windows.");
            return;
        }

        var loopback = NetworkInterface.GetAllNetworkInterfaces().Single(item =>
            item.GetIPProperties().UnicastAddresses.Any(entry => entry.Address.Equals(IPAddress.Loopback)));
        var address = IPAddress.Loopback;
        var entry = loopback.GetIPProperties().UnicastAddresses.Single(a => a.Address.Equals(address));
        var usbBinding = new UsbReceiverBinding(loopback.Id, loopback.Name,
            loopback.GetIPProperties().GetIPv4Properties()!.Index, address, entry.PrefixLength);
        Check(!usbBinding.Allows(IPAddress.Parse("10.3.4.5")), "USB Receiver rejects an off-link control peer");
        string directory = Path.Combine(Path.GetTempPath(), "DriveBench-usb-" + Guid.NewGuid());
        // The disposable trust store and an actual Windows socket interface exercise Receiver lifecycle
        // and protocol without requiring a tethering driver on the test runner.
        using var aes = Aes.Create();
        byte[] Transform(byte[] bytes, bool decrypt)
        {
            using var operation = decrypt ? aes.CreateDecryptor() : aes.CreateEncryptor();
            return operation.TransformFinalBlock(bytes, 0, bytes.Length);
        }
        TrustedDeviceStore Open() => new(directory, bytes => Transform(bytes, false), bytes => Transform(bytes, true));
        try
        {
            string pin, id, secret;
            await using (var wifi = new RemoteReceiver(new FakeOutput(), Open()))
            {
                wifi.Start(address, 0, 0);
                pin = wifi.Fingerprint;
                string token = wifi.OpenPairing(address)!.Value.Text.Split("token=")[1];
                await using var phone = await TestPhone.Connect(wifi, token, false, persistent: true, automatic: true);
                id = phone.DeviceId;
                secret = phone.Credential;
            }

            var output = new FakeOutput();
            await using (var wired = new RemoteReceiver(output, Open()))
            {
                wired.Start(address, 0, 0, usb: usbBinding);
                Check(wired.Fingerprint == pin, "USB retains the Wi-Fi pairing identity");
                var invitation = wired.OpenPairing(address)!.Value.Text;
                Check(invitation.EndsWith("&link=usb"), "USB QR explicitly identifies the transport");
                await RejectTransport(wired, Wire.Token(), usb: false);

                await using var phone = await TestPhone.Connect(wired, secret, true, persistent: true,
                    deviceId: id, automatic: true, usb: true);
                phone.AutoActivate = true;
                await phone.Wait(() => wired.View.Armed && phone.Armed && phone.NeutralFeedback, "automatic wired activation with feedback");
                phone.PacketAgeUs = 70_000;
                phone.Throttle = ushort.MaxValue;
                ulong before = phone.SentInputSequence;
                await phone.Wait(() => phone.SentInputSequence >= before + 5, "aged wired samples sent");
                Check(output.Report.IsNeutral, "authenticated stale wired input cannot move the controller");
                phone.Throttle = 0;
                phone.PacketAgeUs = 0;
                await phone.Wait(() => wired.View.Armed && phone.Armed, "fresh wired samples after the aged burst");
                phone.Throttle = ushort.MaxValue;
                await phone.Wait(() => output.Report.Throttle == 255, "wired input reaches output");
                wired.UsbInterfaceLost();
                Check(wired.ListeningEndpoint == null, "terminal USB instance no longer advertises listener readiness");
                await phone.Wait(() => !wired.View.Connected, "interface loss closes TLS and retires USB session");
                Check(output.Report.IsNeutral && output.AppliedNetworkSequence == 0 && wired.UsbLost &&
                    wired.OpenPairing(address) == null, "USB loss neutralizes, closes enrollment and cannot reuse the epoch");
            }

            await using (var wired = new RemoteReceiver(new FakeOutput(), Open()))
            {
                wired.Start(address, 0, 0, usb: usbBinding);
                await using var reconnected = await TestPhone.Connect(wired, secret, true, persistent: true, deviceId: id,
                    automatic: true, usb: true);
                Check(wired.ListeningEndpoint?.Address.Equals(address) == true, "replacement listener bound to the intended interface");
                Check(reconnected.DeviceId == id && wired.TrustedPhones.Length == 1, "USB loss and replacement preserve the original phone and its trust");
            }
            await using (var wired = new RemoteReceiver(new FakeOutput(), Open()))
            {
                wired.Start(address, 0, 0, usb: usbBinding);
                string token = wired.OpenPairing(address)!.Value.Text.Split("token=")[1].Split('&')[0];
                await using var fresh = await TestPhone.Connect(wired, token, false, persistent: true, automatic: true, usb: true);
                fresh.AutoActivate = true;
                await fresh.Wait(() => wired.View.Armed && fresh.NeutralFeedback, "fresh secure USB enrollment");
            }
            await using (var dual = new RemoteReceiver(output, Open()))
            {
                var local = IPAddress.IPv6Loopback;
                dual.Start(local, 0, 0);
                int lanPort = dual.ControlPort, inputPort = dual.InputPort;
                dual.AddPath(address, usbBinding, lanPort, inputPort);
                Check(dual.EndpointFor(true)?.Port == lanPort && dual.EndpointFor(false)?.Port == lanPort,
                    "Both transports share the standard ports on separate addresses");
                string invite = dual.OpenPairing(local)!.Value.Text.Split("token=")[1];
                try
                {
                    await using var wrong = await TestPhone.Connect(dual, invite, false, persistent: true, usb: true);
                    throw new Exception("LAN invitation accepted on the USB listener");
                }
                catch (EndOfStreamException) { }

                await using var lanPhone = await TestPhone.Connect(dual, invite, false, persistent: true, automatic: true, target: local);
                lanPhone.AutoActivate = true;
                await lanPhone.Wait(() => dual.View.Armed && lanPhone.NeutralFeedback, "LAN activation with USB listener present");
                lanPhone.Throttle = ushort.MaxValue;
                await lanPhone.Wait(() => output.Report.Throttle == 255, "LAN movement before secondary retirement");
                uint epoch = dual.View.Epoch;
                try
                {
                    await using var competing = await TestPhone.Connect(dual, lanPhone.Credential, true, persistent: true,
                        deviceId: lanPhone.DeviceId, usb: true);
                    throw new Exception("A second transport admitted another session");
                }
                catch (EndOfStreamException) { }
                dual.UsbInterfaceLost();
                await dual.RemovePathAsync(true);
                Check(dual.View.Armed && dual.View.Epoch == epoch && output.Report.Throttle == 255,
                    "Secondary USB loss must leave LAN epoch, output and activation intact");
                dual.AddPath(address, usbBinding, lanPort, inputPort);
                await lanPhone.Close();
                await lanPhone.Wait(() => !dual.View.Connected, "LAN session retired before USB reconnect");

                await using var usbPhone = await TestPhone.Connect(dual, lanPhone.Credential, true, persistent: true,
                    deviceId: lanPhone.DeviceId, automatic: true, usb: true);
                usbPhone.AutoActivate = true;
                await usbPhone.Wait(() => dual.View.Armed && dual.View.UsesUsb && usbPhone.NeutralFeedback,
                    "Saved identity and feedback work on USB while LAN listens");
                await dual.RemovePathAsync(false);
                Check(dual.View.Armed && dual.View.UsesUsb, "Removing LAN must leave active USB running");
                await dual.RemovePathAsync(true);
                Check(!dual.View.Connected && output.Report.IsNeutral && dual.ListeningEndpoint == null,
                    "Retiring the active listener drains the session and neutralizes output");
            }
            Console.WriteLine("PASS actual Winsock binding, secure USB enrollment, cross-transport reconnect, bidirectional input and feedback, loss and neutralization");
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
    }

    private static async Task RejectTransport(RemoteReceiver server, string token, bool usb)
    {
        try { await using var rejected = await TestPhone.Connect(server, token, false, automatic: true, usb: usb); }
        catch (InvalidDataException error) when (error.Message.Contains("The selected connection does not match"))
        {
            Check(!server.View.Connected, "transport mismatch cannot establish a session");
            return;
        }
        throw new Exception("Transport mismatch was accepted");
    }

    public static async Task Run()
    {
        string directory = Path.Combine(Path.GetTempPath(), "DriveBench-trust-" + Guid.NewGuid());
        byte[] userKey = RandomNumberGenerator.GetBytes(32);
        byte[] Protect(byte[] plain)
        {
            byte[] nonce = RandomNumberGenerator.GetBytes(12), cipher = new byte[plain.Length], tag = new byte[16];
            using var aes = new AesGcm(userKey, 16);
            aes.Encrypt(nonce, plain, cipher, tag);
            return nonce.Concat(tag).Concat(cipher).ToArray();
        }
        byte[] Unprotect(byte[] encrypted)
        {
            byte[] plain = new byte[encrypted.Length - 28];
            using var aes = new AesGcm(userKey, 16);
            aes.Decrypt(encrypted.AsSpan(0, 12), encrypted.AsSpan(28), encrypted.AsSpan(12, 16), plain);
            return plain;
        }
        TrustedDeviceStore Open() => new(directory, Protect, Unprotect);
        try
        {
            await CheckRenewal(directory + "-renewal", Protect, Unprotect);
            string pin, id, secret, secondId, secondSecret;
            ulong oldSession;
            using (var store = Open())
            {
                bool blocked = false;
                try { using var duplicate = Open(); } catch (IOException) { blocked = true; }
                Check(blocked, "concurrent receiver installation identity access is rejected");
                var device = store.Enroll("Same name", Wire.Token(), Wire.Token());
                Check(store.Enroll("Same name", device.Id, device.Secret) == device && store.Phones.Length == 1,
                    "a fresh invitation after a lost welcome or vault write reuses the same enrollment");
                Check(store.Enroll("Same name", Wire.Token(), Wire.Token()).Id != device.Id && store.Phones.Length == 2,
                    "distinct same-name phones retain separate trust");
                string nonce = Wire.Token(), pinForDiscovery = new('a', 64);
                string oldEndpoint = "fe800000000000000000000000000002 49174";
                string newEndpoint = "fe800000000000000000000000000003 49174";
                var allowed = store.SignUsbEndpoint(device.Id, nonce, pinForDiscovery, newEndpoint);
                Check(allowed != null && allowed != store.SignUsbEndpoint(device.Id, nonce, pinForDiscovery, oldEndpoint) &&
                    allowed != store.SignUsbEndpoint(device.Id, Wire.Token(), pinForDiscovery, newEndpoint) &&
                    store.SignUsbEndpoint(Wire.Token(), nonce, pinForDiscovery, newEndpoint) == null,
                    "USB endpoint proof binds the new address and nonce to a saved phone");
                bool conflicts = false;
                try { store.Enroll("Same name", device.Id, Wire.Token()); } catch (InvalidDataException) { conflicts = true; }
                Check(conflicts && store.Phones.Length == 2, "conflicting enrollment cannot replace an existing credential");
                Check(!Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(directory, "trusted-devices.bin")))
                    .Contains(device.Secret), "the store writes only protected identity and credential bytes");
                store.ForgetAll();
            }

            await using (var server = new RemoteReceiver(new FakeOutput(), Open()))
            {
                server.Start(IPAddress.Loopback, 0, 0);
                string invitation = server.OpenPairing(IPAddress.Loopback)!.Value.Text.Split("token=")[1];
                async Task<TestPhone?> Claim()
                {
                    try { return await TestPhone.Connect(server, invitation, false, persistent: true); }
                    catch (Exception ex) when (ex is IOException or InvalidOperationException) { return null; }
                }
                var claims = await Task.WhenAll(Claim(), Claim());
                Check(claims.Count(p => p != null) == 1 && server.View.Connected && !server.View.Armed,
                    "simultaneous persistent QR claims create exactly one disarmed session");
                var winner = claims.Single(p => p != null)!;
                await winner.Close();
                await winner.Wait(() => !server.View.Connected, "close simultaneous enrollment winner");
                await winner.DisposeAsync();
                Check(server.ForgetTrustedPhones(), "concurrent enrollment can be explicitly revoked");
            }

            await using (var server = new RemoteReceiver(new FakeOutput(), Open()))
            {
                server.Start(IPAddress.Loopback, 0, 0);
                pin = server.Fingerprint;
                string token = server.OpenPairing(IPAddress.Loopback)!.Value.Text.Split("token=")[1];
                await using var first = await TestPhone.Connect(server, token, false, persistent: true);
                id = first.DeviceId; secret = first.Credential; oldSession = first.Session;
                await first.Wait(() => server.View.Sync, "first trusted phone clock");
                Check(!server.View.Armed && id.Length == 43, "QR creates a persistent phone identity without arming");
                Check(!server.ForgetTrustedPhones(), "revocation cannot disrupt an active phone");
                await first.Close();
                await first.Wait(() => !server.View.Connected, "close first phone");
                token = server.OpenPairing(IPAddress.Loopback)!.Value.Text.Split("token=")[1];
                await using var second = await TestPhone.Connect(server, token, false, persistent: true);
                secondId = second.DeviceId; secondSecret = second.Credential;
                await second.Close();
                await second.Wait(() => !server.View.Connected, "close second phone");
            }

            var resumedOutput = new FakeOutput();
            await using (var server = new RemoteReceiver(resumedOutput, Open()))
            {
                server.Start(IPAddress.Loopback, 0, 0);
                Check(server.Fingerprint == pin, "fresh receiver and store instances preserve the TLS identity");
                await RejectProof(server, id, secret, null, expectChallenge: false, authVersion: 3);
                await RejectProof(server, id, Wire.Token(), null);
                await using (var phone = await TestPhone.Connect(server, secret, true, persistent: true, deviceId: id))
                {
                    await phone.Wait(() => server.View.Sync && phone.NeutralFeedback, "restarted trusted connection");
                    Check(phone.Session != oldSession && !server.View.Armed,
                        "persisted trust reconnects with fresh traffic keys and a new disarmed session");
                    phone.Arm();
                    await phone.Wait(() => server.View.Armed && phone.Armed, "explicit Resume after saved reconnect");
                    phone.Throttle = 65535;
                    await phone.Wait(() => resumedOutput.Report.Throttle == 255, "fresh driving after saved reconnect");
                    bool rejected = false;
                    try { await using var other = await TestPhone.Connect(server, secondSecret, true,
                        persistent: true, deviceId: secondId); }
                    catch (Exception ex) when (ex is IOException or InvalidOperationException) { rejected = true; }
                    Check(rejected && server.View.Connected && server.View.Armed && resumedOutput.Report.Throttle == 255,
                        "a second trusted phone cannot take over or neutralize a driving phone");
                    phone.Stop();
                    await phone.Wait(() => !server.View.Armed && resumedOutput.Report.Throttle == 0, "saved-session Stop neutralizes");
                    Check(!server.View.Armed, "persistent authentication preserves explicit Resume and Stop");
                    await phone.Close();
                    await phone.Wait(() => !server.View.Connected, "close restarted connection");
                }
                string captured = await RejectProof(server, id, secret, new string('A', 43));
                await RejectProof(server, id, secret, captured);
                await using (var second = await TestPhone.Connect(server, secondSecret, true, persistent: true, deviceId: secondId))
                {
                    Check(server.View.Connected && !server.View.Armed, "the second saved phone also survives receiver restart");
                    await second.Close();
                    await second.Wait(() => !server.View.Connected, "second saved phone closes");
                }
                await RejectProof(server, id, secret, null, beforeProof: () =>
                    Check(server.ForgetTrustedPhones(), "revocation during a pending challenge persists before admission"));
            }

            await using (var server = new RemoteReceiver(new FakeOutput(), Open()))
            {
                server.Start(IPAddress.Loopback, 0, 0);
                Check(server.Fingerprint == pin, "forgetting phones retains the verified PC identity");
                await RejectProof(server, id, secret, null, expectChallenge: false);
                await RejectProof(server, secondId, secondSecret, null, expectChallenge: false);
                Check(!server.View.Connected, "revoked credentials remain rejected after another receiver restart");
            }
            string revokedId, revokedSecret, keptId, keptSecret;
            using (var store = Open())
            {
                var target = store.Enroll("My phone\n\u202e");
                var kept = store.Enroll("Other phone");
                (revokedId, revokedSecret, keptId, keptSecret) = (target.Id, target.Secret, kept.Id, kept.Secret);
                Check(store.Phones.Single(p => p.Id == target.Id).Name == "My phone", "friendly names are bounded display-only and strip controls");
                Check(TrustedDeviceStore.FriendlyName(new string('x', 500)).Length == 48 && TrustedDeviceStore.FriendlyName(null) == "Previously paired phone", "legacy phones and oversized names have safe display names");
            }
            await using (var server = new RemoteReceiver(new FakeOutput(), Open()))
            {
                server.Start(IPAddress.Loopback, 0, 0);
                Check(server.TrustedPhones.Length == 2, "individual phone names survive store restart");
                await RejectProof(server, revokedId, revokedSecret, null, beforeProof: () =>
                    Check(server.RevokeTrustedPhone(revokedId), "individual revocation during a pending challenge succeeds"));
                Check(!server.RevokeTrustedPhone(revokedId) && server.TrustedPhones.Single().Id == keptId, "duplicate revoke is harmless and unrelated phone retained");
                await using var kept = await TestPhone.Connect(server, keptSecret, true, persistent: true, deviceId: keptId);
                await kept.Wait(() => server.View.Sync, "remaining phone sync");
                Check(!server.RevokeTrustedPhone(keptId), "individual revoke cannot terminate an active session");
                Check(server.OpenPairing(IPAddress.Loopback) == null && server.View.Connected, "opening invitation during active session leaves phone connected");
                await kept.Close(); await kept.Wait(() => !server.View.Connected, "remaining phone close");
                string invitation = server.OpenPairing(IPAddress.Loopback)!.Value.Text;
                Check(server.RevokeTrustedPhone(keptId) && server.View.PairingExpiresUs > 0, "revocation does not cancel independent QR invitation");
            }
            await using (var server = new RemoteReceiver(new FakeOutput(), Open()))
            {
                server.Start(IPAddress.Loopback, 0, 0);
                await RejectProof(server, revokedId, revokedSecret, null, expectChallenge: false);
                Check(server.TrustedPhones.Length == 0, "individual revocation survives application restart");
            }
            byte[] valid = File.ReadAllBytes(Path.Combine(directory, "trusted-devices.bin"));
            valid[^1] ^= 1;
            File.WriteAllBytes(Path.Combine(directory, "trusted-devices.bin"), valid);
            bool corruptRejected = false;
            try { using var corrupt = Open(); } catch (IOException) { corruptRejected = true; }
            Check(corruptRejected, "tampered trust data fails closed without generating a new identity");
            string expected = TrustedDeviceStore.Proof(new string('A', 43), new string('B', 43),
                new string('C', 43), new string('d', 64));
            Check(expected == "Xw8wXm9s3GyM73HU2kcuiS5Zf-IPJc_0blHgyW_qM3E", "C# and Android reconnect proof share the same fixed vector");
            StoreFailures(Protect, Unprotect);
        }
        finally { CryptographicOperations.ZeroMemory(userKey); Directory.Delete(directory, true); }
    }

    private static async Task CheckRenewal(string directory, Func<byte[], byte[]> protect, Func<byte[], byte[]> unprotect)
    {
        bool failSave = false;
        byte[] Protect(byte[] bytes) => failSave ? throw new IOException("Injected persistence failure") : protect(bytes);
        TrustedDeviceStore Open() => new(directory, Protect, unprotect, DateTimeOffset.UtcNow.AddYears(-2));
        string path = Path.Combine(directory, "trusted-devices.bin");
        string renewedPin;
        try
        {
            await using (var server = new RemoteReceiver(new FakeOutput(), Open()))
            {
                server.Start(IPAddress.Loopback, 0, 0);
                string prior = server.Fingerprint;
                Check(server.IdentityHealth == ReceiverIdentityHealth.Expired &&
                    server.OpenPairing(IPAddress.Loopback) == null, "expired identity cannot issue QR invitations");
                Check(server.IdentityHealthAt(server.IdentityExpires.AddDays(-15)) == ReceiverIdentityHealth.ExpiringSoon,
                    "identity warns within 30 days of expiry");
                byte[] priorRecord = File.ReadAllBytes(path);
                failSave = true;
                try
                {
                    server.RenewIdentity();
                    throw new InvalidOperationException("Renewal reported success after failed persistence");
                }
                catch (IOException) { }
                finally { failSave = false; }
                Check(server.Fingerprint == prior && priorRecord.SequenceEqual(File.ReadAllBytes(path)),
                    "failed renewal preserves both in-memory and committed identity");
                Check(server.RenewIdentity() && server.IdentityHealth == ReceiverIdentityHealth.Valid, "explicit renewal creates a valid identity");
                renewedPin = server.Fingerprint;
                Check(renewedPin != prior, "renewed identity has a different fingerprint");
                string token = server.OpenPairing(IPAddress.Loopback)!.Value.Text.Split("token=")[1];
                try
                {
                    await using var obsolete = await TestPhone.Connect(server, token, false, persistent: true, pinnedIdentity: prior);
                    throw new InvalidOperationException("Old fingerprint authenticated the replacement");
                }
                catch (AuthenticationException) { }
                await using var phone = await TestPhone.Connect(server, token, false, persistent: true);
                Check(!server.RenewIdentity() && server.TrustedPhones.Length == 1, "renewal cannot retire an active phone");
                await phone.Close();
                await phone.Wait(() => !server.View.Connected, "renewal fixture phone disconnects");
                await RejectProof(server, phone.DeviceId, phone.Credential, null, beforeProof: () =>
                    Check(server.RenewIdentity() && server.TrustedPhones.Length == 0,
                        "renewal removes prior phone credentials during an in-flight challenge"));
                await RejectProof(server, phone.DeviceId, phone.Credential, null, expectChallenge: false);
                renewedPin = server.Fingerprint;
            }
            // An interrupted write may leave a staging file. Only the committed store is loaded.
            File.WriteAllText(path + ".tmp", "uncommitted");
            await using var reopened = new RemoteReceiver(new FakeOutput(), Open());
            Check(reopened.Fingerprint == renewedPin && reopened.TrustedPhones.Length == 0,
                "restart ignores uncommitted renewal data");
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
    }

    private static async Task<string> RejectProof(RemoteReceiver server, string id, string secret, string? supplied,
        bool expectChallenge = true, Action? beforeProof = null, int authVersion = 2)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var socket = new TcpClient();
        await socket.ConnectAsync(IPAddress.Loopback, server.ControlPort, timeout.Token);
        using var tls = new SslStream(socket.GetStream(), false, (_, cert, _, _) =>
            cert != null && Convert.ToHexString(SHA256.HashData(cert.GetRawCertData()))
                .Equals(server.Fingerprint, StringComparison.OrdinalIgnoreCase));
        await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = "DriveBench-test" }, timeout.Token);
        await ControlFraming.WriteAsync(tls, new { v = 1, recovery = 4, token = "", resume = true, name = "Test",
            auth = authVersion, device = id }, timeout.Token);
        string proof = "";
        try
        {
            var challenge = await ControlFraming.ReadAsync(tls, timeout.Token);
            if (!expectChallenge) throw new Exception("Revoked device received a challenge");
            proof = TrustedDeviceStore.Proof(secret, id, challenge.GetProperty("nonce").GetString()!, server.Fingerprint);
            beforeProof?.Invoke();
            await ControlFraming.WriteAsync(tls, new { type = "proof", proof = supplied ?? proof }, timeout.Token);
            _ = await ControlFraming.ReadAsync(tls, timeout.Token);
            throw new Exception("Invalid credential or replay received a welcome");
        }
        catch (EndOfStreamException) { }
        Check(!server.View.Connected, "invalid, stale or revoked proof creates no session");
        await TestPhone.WaitForReceiverControlWorkers(server);
        return proof;
    }

    private static void StoreFailures(Func<byte[], byte[]> protect, Func<byte[], byte[]> unprotect)
    {
        string directory = Path.Combine(Path.GetTempPath(), "DriveBench-trust-write-" + Guid.NewGuid());
        bool fail = false;
        byte[] Protect(byte[] plain) => fail ? throw new IOException("Injected storage failure") : protect(plain);
        try
        {
            string pin, id, secret;
            using (var store = new TrustedDeviceStore(directory, Protect, unprotect))
            {
                using var cert = store.LoadCertificate();
                pin = Convert.ToHexString(SHA256.HashData(cert.RawData)).ToLowerInvariant();
                var device = store.Enroll(); (id, secret) = (device.Id, device.Secret);
                fail = true;
                try { store.RememberName(id, "Renamed"); throw new Exception("Rename pretended to succeed"); } catch (IOException) { }
                Check(store.Phones.Single().Name == "Previously paired phone", "failed friendly-name update preserves the prior protected record");
                try { store.Revoke(id); throw new Exception("Individual revocation pretended to succeed"); } catch (IOException) { }
                Check(store.Contains(id), "failed individual revocation restores memory and leaves disk unchanged");
                try { store.ForgetAll(); throw new Exception("Revocation pretended to succeed"); } catch (IOException) { }
                Check(store.Contains(id), "failed revocation retains the current credential in memory");
                try { store.Enroll(); throw new Exception("Enrollment pretended to succeed"); } catch (IOException) { }
            }
            File.WriteAllBytes(Path.Combine(directory, "trusted-devices.bin.tmp"), [1, 2, 3]);
            fail = false;
            using (var store = new TrustedDeviceStore(directory, Protect, unprotect))
            {
                string nonce = Wire.Token();
                Check(store.Verify(id, nonce, pin, TrustedDeviceStore.Proof(secret, id, nonce, pin)),
                    "an interrupted temporary write preserves the last committed trust record");
                for (int i = 1; i < 32; i++) store.Enroll();
                bool full = false;
                try { store.Enroll(); } catch (InvalidDataException) { full = true; }
                Check(full && store.Contains(id), "trusted-phone storage is bounded without evicting existing trust");
            }
        }
        finally { Directory.Delete(directory, true); }
    }

    private static void Check(bool condition, string reason)
    {
        if (!condition) throw new Exception("FAIL: " + reason);
        Console.WriteLine("PASS " + reason);
    }
}
