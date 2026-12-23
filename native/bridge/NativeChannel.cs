using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;
namespace DriveBench.Transport;

public sealed partial class TrustedDeviceStore
{
    // The supervisor supplies its own redirected anonymous pipes. Only a
    // locally trusted child can be given a TLS signing identity.
    internal static void ServeNative(NativeLease lease, Stream fromChild, Stream toChild, Action<int,string,byte[]>? listening=null, NativeReceiver? receiver=null)
    {
        void Send(byte[] b)
        {
            Span<byte> header = stackalloc byte[2];
            BinaryPrimitives.WriteUInt16BigEndian(header, checked((ushort)b.Length));
            toChild.Write(header);
            toChild.Write(b);
            toChild.Flush();
        }
        var (leaf,key) = lease.TlsIdentity();
        try { Send(lease.Anchor); Send(leaf); Send(key); }
        finally { CryptographicOperations.ZeroMemory(key); }
        bool ready=false;
        Span<byte> size = stackalloc byte[2];
        while (true)
        {
            int count=fromChild.Read(size);
            if (ready && count==0) return;
            if (count==0) throw new EndOfStreamException();
            if (count==1) fromChild.ReadExactly(size[1..]);
            int n=BinaryPrimitives.ReadUInt16BigEndian(size);
            if (n>=0xff00 && receiver!=null && ready)
            {
                receiver.Binary(n,fromChild,toChild);
                continue;
            }
            if (n is <2 or >4096) throw new InvalidDataException();
            byte[] frame=new byte[n];
            try
            {
                fromChild.ReadExactly(frame);
                using var doc=JsonDocument.Parse(frame);
                if (!ready)
                {
                    if (doc.RootElement.GetProperty("op").GetString()!="ready" ||
                        doc.RootElement.GetProperty("pin").GetString()!=lease.Pin) throw new InvalidDataException();
                    ready=true;
                    continue;
                }
                if (listening!=null && doc.RootElement.GetProperty("op").GetString()=="listening")
                {
                    listening(doc.RootElement.GetProperty("port").GetInt32(),
                        doc.RootElement.GetProperty("token").GetString()!,leaf);
                    listening=null;
                    continue;
                }
                if (receiver!=null && receiver.Notification(doc.RootElement)) continue;
                bool ok = receiver!=null ? receiver.Authorize(doc.RootElement) : lease.Request(doc.RootElement);
                Send(JsonSerializer.SerializeToUtf8Bytes(new {ok, record=ok ? receiver?.CapturePath : null}));
            }
            finally { CryptographicOperations.ZeroMemory(frame); }
        }
    }
}
