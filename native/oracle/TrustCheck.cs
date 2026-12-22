using DriveBench.Transport;
using System.Security.Cryptography;
using System.Text.Json;

static class TrustCheck
{
    public static void Run(bool broker=false,string? engine=null,string? host=null,bool live=false,bool rustHost=false)
    {
        string dir = Directory.CreateTempSubdirectory("native-store-").FullName;
        byte[] key = RandomNumberGenerator.GetBytes(32);
        // Outside Windows the fixture protects temporary records with an ephemeral test key.
        byte[] Protect(byte[] input)
        {
            var b = new byte[28 + input.Length];
            RandomNumberGenerator.Fill(b.AsSpan(0,12));
            using var a = new AesGcm(key,16);
            a.Encrypt(b.AsSpan(0,12),input,b.AsSpan(28),b.AsSpan(12,16));
            return b;
        }
        byte[] Open(byte[] input)
        {
            using var a = new AesGcm(key,16);
            var b = new byte[input.Length-28];
            a.Decrypt(input.AsSpan(0,12),input.AsSpan(28),input.AsSpan(12,16),b);
            return b;
        }
        TrustedDeviceStore Store(string path) => OperatingSystem.IsWindows() ? TrustedDeviceStore.OpenUserStore(path)
            : new TrustedDeviceStore(path,Protect,Open);
        try
        {
            if (engine != null && host != null)
            {
                if(live){using var liveStore=Store(dir);ReceiverCheck.Run(liveStore,engine,host).GetAwaiter().GetResult();return;}
                TrustedDeviceStore.ProbeNativeAsync(engine,host,CancellationToken.None,Store,rustHost).GetAwaiter().GetResult();
                Console.WriteLine("supervised dry run OK");
                return;
            }
            if (broker)
            {
                using var store=Store(dir);
                using var bridge=store.AcquireNativeLease();
                TrustedDeviceStore.ServeNative(bridge,Console.OpenStandardInput(),Console.OpenStandardOutput());
                return;
            }
            using(var fixture=Store(Path.Combine(dir,"allocation"))) AdapterCheck.Check(fixture).GetAwaiter().GetResult();
            string phone = Wire.Token(), secret = Wire.Token(), nonce = Wire.Token(), pin;
            using (var s = Store(dir))
            {
                s.Enroll("Existing",phone,secret);
                using var lease = s.AcquireNativeLease();
                pin = lease.Pin;
                var (leaf, pk) = lease.TlsIdentity();
                try
                {
                    using var tls = System.Security.Cryptography.X509Certificates.X509CertificateLoader.LoadCertificate(leaf);
                    using var signing = ECDsa.Create();
                    signing.ImportPkcs8PrivateKey(pk,out _);
                    if (!tls.GetPublicKey().AsSpan(1).SequenceEqual(signing.ExportParameters(false).Q.X!.Concat(signing.ExportParameters(false).Q.Y!).ToArray()))
                        throw new Exception("Mismatched TLS key");
                }
                finally {CryptographicOperations.ZeroMemory(pk);}
                if (!lease.Request(JsonSerializer.SerializeToElement(new{op="enroll",device=Wire.Token(),secret=Wire.Token(),pin}))) throw new Exception();
            }
            using var reopened = Store(dir);
            using var resumed = reopened.AcquireNativeLease();
            bool Check(string proof) => resumed.Request(JsonSerializer.SerializeToElement(new{op="verify",device=phone,nonce,pin,proof}));
            if (resumed.Pin!=pin || reopened.ReviewPhones().Phones.Length!=2 || Check(Wire.Token()) ||
                !Check(TrustedDeviceStore.Proof(secret,phone,nonce,pin))) throw new Exception();
            Console.WriteLine("trust reopen, existing proof, rejection, enrollment, leaf key OK");
        }
        finally {CryptographicOperations.ZeroMemory(key); Directory.Delete(dir,true);}
    }
}
