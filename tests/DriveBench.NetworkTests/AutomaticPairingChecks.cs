using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text.Json;
using DriveBench.Transport;

internal static class AutomaticPairingChecks
{
    public static async Task Run()
    {
        // Exercise the production 60-second invitation rather than injecting a short timeout.
        Task expiry = VerifyExpiry();
        await VerifyCredentialsAndActiveSession();
        await VerifyConcurrentRedemption();
        await expiry;
    }

    private static async Task VerifyCredentialsAndActiveSession()
    {
        var output = new FakeOutput();
        await using var server = new RemoteReceiver(output);
        Check(server.OpenPairing(IPAddress.Loopback) == null, "an invitation requires a running receiver");
        server.Start(IPAddress.Loopback, 0, 0);
        await Reject(server, Hello(Wire.Token()));
        Check(server.View.PairingExpiresUs == 0 && !server.View.Connected,
            "starting the listener alone authorizes no phone");

        var cancelled = GetInvitation(server);
        Check(server.CancelPairing(cancelled.ExpiresUs) && server.View.PairingExpiresUs == 0,
            "cancelling the displayed invitation revokes it in the Receiver");
        await Reject(server, Hello(cancelled.Token));

        var superseded = GetInvitation(server);
        var invitation = GetInvitation(server);
        Check(!server.CancelPairing(superseded.ExpiresUs) && server.View.PairingExpiresUs == invitation.ExpiresUs,
            "stale cancellation cannot revoke a newer invitation");
        await Reject(server, Hello(superseded.Token));
        await Reject(server, Hello(Wire.Token()));
        await Reject(server, new { v = 1, recovery = 4, token = invitation.Token, resume = "false", name = "Test" });
        await Reject(server, new { v = 1, recovery = 4, token = invitation.Token, resume = false });
        Check(server.View.PairingExpiresUs == invitation.ExpiresUs && !server.View.Connected,
            "wrong, superseded and malformed requests leave the current invitation available");

        using (var wrongPc = new TlsPhone())
        {
            bool rejected = false;
            try { await wrongPc.Dial(server, new string('0', 64)); }
            catch (AuthenticationException) { rejected = true; }
            Check(rejected && server.View.PairingExpiresUs == invitation.ExpiresUs && !server.View.Connected,
                "the wrong receiver certificate fails TLS before sending the invitation");
        }

        await using var phone = await TestPhone.Connect(server, invitation.Token, false);
        await phone.Wait(() => server.View.Sync && phone.NeutralFeedback, "sync and authenticated neutral feedback");
        Check(server.View.Connected && !server.View.Armed && server.View.PairingExpiresUs == 0,
            "a valid invitation establishes an authenticated session automatically and consumes the QR");
        Check(!server.CancelPairing(invitation.ExpiresUs) && server.View.Connected,
            "cancelling a redeemed invitation cannot disconnect a phone");
        phone.Arm();
        await phone.Wait(() => server.View.Armed && phone.Armed, "explicit Resume");
        phone.Throttle = 65535;
        await phone.Wait(() => output.Report.Throttle == 255, "authenticated driving");
        Check(server.OpenPairing(IPAddress.Loopback) == null,
            "a request to create a QR while driving cannot retire the active phone");
        await Reject(server, Hello(invitation.Token));
        await Reject(server, Hello(phone.Credential, resume: true));
        Check(server.View.Armed && server.View.Connected && output.Report.Throttle == 255,
            "second-phone pairing and reconnect cannot disrupt the active output");

        await phone.Close();
        await phone.Wait(() => !server.View.Connected, "first phone disconnected");
        await Reject(server, Hello(invitation.Token));
        Check(!server.View.Connected, "consumed QR cannot be replayed after the phone disconnects");
        await using var reconnected = await TestPhone.Connect(server, phone.Credential, true);
        Check(server.View.Connected && !server.View.Armed, "remembered reconnect still uses its separate credential");
    }

    private static async Task VerifyConcurrentRedemption()
    {
        await using var server = new RemoteReceiver(new FakeOutput());
        server.Start(IPAddress.Loopback, 0, 0);
        var invitation = GetInvitation(server);
        using var first = new TlsPhone();
        using var second = new TlsPhone();
        await Task.WhenAll(first.Dial(server, invitation.Pin), second.Dial(server, invitation.Pin));
        var results = await Task.WhenAll(first.Claim(Hello(invitation.Token)), second.Claim(Hello(invitation.Token)));
        Check(results.Count(result => result) == 1 && server.View.Connected && server.View.PairingExpiresUs == 0,
            "two TLS-authenticated clients claiming the same QR get exactly one welcome");
    }

    private static async Task VerifyExpiry()
    {
        await using var server = new RemoteReceiver(new FakeOutput());
        server.Start(IPAddress.Loopback, 0, 0);
        long before = MonoClock.Us;
        var invitation = GetInvitation(server);
        Check(invitation.ExpiresUs >= before + 60_000_000 && invitation.ExpiresUs <= MonoClock.Us + 60_000_000,
            "invitation deadline is 60 seconds on the receiver monotonic clock");
        await Task.Delay(TimeSpan.FromMicroseconds(Math.Max(1, invitation.ExpiresUs - MonoClock.Us + 10_000)));
        await Reject(server, Hello(invitation.Token));
        Check(!server.View.Connected, "expired QR cannot establish a session");
        var fresh = GetInvitation(server);
        await using var phone = await TestPhone.Connect(server, fresh.Token, false);
        Check(server.View.Connected && !server.View.Armed, "explicitly creating a new QR after expiry restores pairing");
    }

    private static async Task Reject(RemoteReceiver server, object hello)
    {
        using var phone = new TlsPhone();
        await phone.Dial(server, server.Fingerprint);
        if (await phone.Claim(hello)) throw new Exception("FAIL: rejected request received a welcome");
    }

    private static object Hello(string token, bool resume = false) =>
        new { v = 1, recovery = 4, token, resume, name = "Loopback test phone" };

    private static (string Token, string Pin, long ExpiresUs) GetInvitation(RemoteReceiver server)
    {
        var invitation = server.OpenPairing(IPAddress.Loopback) ?? throw new Exception("Expected an invitation");
        string[] fields = new Uri(invitation.Text).Query.TrimStart('?').Split('&');
        return (fields.Single(f => f.StartsWith("token="))[6..], fields.Single(f => f.StartsWith("pin="))[4..],
            invitation.ExpiresUs);
    }

    private static void Check(bool condition, string name)
    {
        if (!condition) throw new Exception("FAIL: " + name);
        Console.WriteLine("PASS " + name);
    }

    private sealed class TlsPhone : IDisposable
    {
        private readonly TcpClient _socket = new();
        private readonly CancellationTokenSource _timeout = new(TimeSpan.FromSeconds(5));
        private SslStream? _stream;

        public async Task Dial(RemoteReceiver server, string pin)
        {
            await _socket.ConnectAsync(IPAddress.Loopback, server.ControlPort, _timeout.Token);
            _stream = new SslStream(_socket.GetStream(), false, (_, cert, _, _) =>
                cert != null && Convert.ToHexString(SHA256.HashData(cert.GetRawCertData()))
                    .Equals(pin, StringComparison.OrdinalIgnoreCase));
            await _stream.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = "DriveBench-test" },
                _timeout.Token);
        }

        public async Task<bool> Claim(object hello)
        {
            await ControlFraming.WriteAsync(_stream!, hello, _timeout.Token);
            JsonElement reply;
            try { reply = await ControlFraming.ReadAsync(_stream!, _timeout.Token); }
            catch (EndOfStreamException) { return false; }
            return reply.GetProperty("type").GetString() switch
            {
                "welcome" => true,
                "error" => false,
                _ => throw new Exception("Unexpected pairing response")
            };
        }

        public void Dispose()
        {
            _stream?.Dispose();
            _socket.Dispose();
            _timeout.Dispose();
        }
    }
}
