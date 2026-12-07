using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace DriveBench.Transport;

/// <summary>Scoped USB rendezvous for previously enrolled phones. TCP still uses pinned TLS and saved trust.</summary>
internal static class UsbEndpointDiscovery
{
    internal const int Port = 49176;
    internal static readonly IPAddress Group4 = IPAddress.Parse("239.255.77.47");
    internal static readonly IPAddress Group6 = IPAddress.Parse("ff12::db47");

    internal static async Task Listen(UsbReceiverBinding binding, int controlPort, Func<string, string, string, string?> sign,
        Action<SocketException> failed, CancellationToken stop)
    {
        try
        {
            using var queries = new Socket(binding.Address.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
            using var replies = new Socket(binding.Address.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
            bool v6 = binding.Address.IsIPv6LinkLocal;
            var level = v6 ? SocketOptionLevel.IPv6 : SocketOptionLevel.IP;
            var any = v6 ? IPAddress.IPv6Any : IPAddress.Any;
            queries.ExclusiveAddressUse = true;
            queries.SetSocketOption(level, SocketOptionName.PacketInformation, true);
            queries.Bind(new IPEndPoint(any, Port));
            if (v6) queries.SetSocketOption(level, SocketOptionName.AddMembership, new IPv6MulticastOption(Group6, binding.Index));
            else queries.SetSocketOption(level, SocketOptionName.AddMembership, new MulticastOption(Group4, binding.Address));
            binding.Configure(replies);
            replies.Bind(new IPEndPoint(binding.Address, 0));
            string endpoint = $"{Convert.ToHexStringLower(binding.Address.GetAddressBytes())} {controlPort}";
            byte[] buffer = new byte[160];
            long nextProof = 0;
            while (!stop.IsCancellationRequested)
            {
                SocketReceiveMessageFromResult received;
                try { received = await queries.ReceiveMessageFromAsync(buffer, SocketFlags.None, new IPEndPoint(any, 0), stop); }
                catch (SocketException ex) when (ex.SocketErrorCode == SocketError.MessageSize) { continue; }
                var peer = (IPEndPoint)received.RemoteEndPoint;
                if (received.PacketInformation.Interface != binding.Index ||
                    !Equals(received.PacketInformation.Address, v6 ? Group6 : Group4)) continue;
                if (v6 && peer.Address.IsIPv6LinkLocal && peer.Address.ScopeId == 0)
                    peer = new IPEndPoint(new IPAddress(peer.Address.GetAddressBytes(), binding.Index), peer.Port);
                if (!binding.Allows(peer.Address) || received.ReceivedBytes != 94) continue;
                var query = Encoding.ASCII.GetString(buffer, 0, received.ReceivedBytes).Split(' ');
                if (query.Length != 3 || query[0] != "DBUSB1") continue;
                long now = Stopwatch.GetTimestamp();
                if (now < nextProof) continue;
                nextProof = now + Stopwatch.Frequency / 20;
                var mac = sign(query[1], query[2], endpoint);
                if (mac == null) continue;
                byte[] reply = Encoding.ASCII.GetBytes($"DBUSB1 {query[2]} {endpoint} {mac}");
                try { await replies.SendToAsync(reply, SocketFlags.None, peer, stop); }
                catch (SocketException) { /* The peer or selected link may have disappeared. */ }
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (SocketException ex) { if (!stop.IsCancellationRequested) failed(ex); }
    }
}
