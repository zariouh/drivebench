using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;

namespace DriveBench.Transport;

// Compiled only for the migration harness. Never put keys on a command line,
// in a temporary file, or in a second installation database.
public sealed partial class TrustedDeviceStore
{
    public sealed class NativeLease : IDisposable
    {
        private readonly TrustedDeviceStore store;
        internal volatile bool Connected;
        internal Action? RevokeInvitation;
        public byte[] Anchor { get; }
        public string Pin { get; }
        internal NativeLease(TrustedDeviceStore owner)
        {
            store = owner;
            using var identity = owner.LoadCertificate();
            Anchor = identity.RawData;
            Pin = Convert.ToHexStringLower(SHA256.HashData(Anchor));
        }

        // Private inherited channel only. The caller owns and clears the key.
        internal (byte[] Leaf, byte[] Key) TlsIdentity()
        {
            lock (store.Gate)
            {
                Check();
                using var anchor = X509CertificateLoader.LoadPkcs12(store._saved.Certificate, null,
                    X509KeyStorageFlags.EphemeralKeySet | X509KeyStorageFlags.Exportable);
                using var key = anchor.GetECDsaPrivateKey() ?? throw new CryptographicException();
                using var leaf = store.IssueLeaf(DateTimeOffset.UtcNow);
                return (leaf.RawData, key.ExportPkcs8PrivateKey());
            }
        }

        private void Check()
        {
            ObjectDisposedException.ThrowIf(!store._lease.CanRead || store._native != this, this);
        }

        internal bool Request(JsonElement request)
        {
            string Field(string name) => request.GetProperty(name).GetString() ?? throw new InvalidDataException();
            lock (store.Gate)
            {
                Check();
                if (Field("pin") != Pin) return false;
                string id = Field("device");
                switch (Field("op"))
                {
                    case "verify":
                        if (!store.Verify(id, Field("nonce"), Pin, Field("proof"))) return false;
                        if (request.TryGetProperty("name", out var name) && name.ValueKind==JsonValueKind.String)
                            store.RememberName(id,name.GetString());
                        break;
                    case "enroll":
                        store.Enroll(request.TryGetProperty("name", out var n) ? n.GetString() : null, id, Field("secret"));
                        break;
                    default: return false;
                }
                store.Authenticated(id);
                return true;
            }
        }

        public void Dispose()
        {
            lock (store.Gate)
            {
                if (store._native == this) store._native = null;
            }
        }
    }
    private NativeLease? _native;
    public NativeLease AcquireNativeLease()
    {
        lock (Gate)
        {
            ObjectDisposedException.ThrowIf(!_lease.CanRead, this);
            if (_attached != null || _native != null) throw new InvalidOperationException("Listener already owned.");
            return _native = new NativeLease(this);
        }
    }
}
