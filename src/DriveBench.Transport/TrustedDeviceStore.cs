using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;

namespace DriveBench.Transport;

/// <summary>Cold-path, user-protected installation identity and bounded trusted-phone registry.</summary>
public sealed class TrustedDeviceStore : IDisposable
{
    internal sealed record Device(string Id, string Secret, string? Name = null);
    public sealed record Phone(string Id, string Name);
    internal Phone[] Phones => _devices.Select(d => new Phone(d.Id, FriendlyName(d.Name))).ToArray();
    internal static string FriendlyName(string? name) => new string((name ?? "").Where(c => !char.IsControl(c) &&
        char.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.Format).Take(48).ToArray()).Trim() is { Length: > 0 } clean ? clean : "Previously paired phone";
    private sealed record Saved(int Version, byte[] Certificate, Device[] Devices);
    private readonly string _path;
    private readonly Func<byte[], byte[]> _protect;
    private readonly FileStream _lease;
    private Saved _saved;
    private readonly List<Device> _devices;

    public static TrustedDeviceStore OpenUserStore()
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Windows user protection is required");
        string directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "DriveBench", "trust");
        return new(directory, data => UserProtection.Transform(data, protect: true),
            data => UserProtection.Transform(data, protect: false));
    }

    internal TrustedDeviceStore(string directory, Func<byte[], byte[]> protect, Func<byte[], byte[]> unprotect,
        DateTimeOffset? issuedAt = null)
    {
        Directory.CreateDirectory(directory);
        _path = Path.Combine(directory, "trusted-devices.bin");
        _protect = protect;
        _lease = new FileStream(Path.Combine(directory, "installation.lock"), FileMode.OpenOrCreate,
            FileAccess.ReadWrite, FileShare.None);
        try
        {
            if (File.Exists(_path))
            {
                if (new FileInfo(_path).Length > 65_536) throw new InvalidDataException();
                byte[] plain = unprotect(File.ReadAllBytes(_path));
                try { _saved = JsonSerializer.Deserialize<Saved>(plain) ?? throw new InvalidDataException(); }
                finally { CryptographicOperations.ZeroMemory(plain); }
                if (_saved.Version != 2 || _saved.Certificate is not { Length: > 0 and < 16_384 } ||
                    _saved.Devices is not { Length: <= 32 } ||
                    _saved.Devices.Any(d => !ValidToken(d.Id) || !ValidToken(d.Secret)) ||
                    _saved.Devices.Select(d => d.Id).Distinct().Count() != _saved.Devices.Length)
                    throw new InvalidDataException();
            }
            else
            {
                _saved = new(2, NewCertificate(issuedAt ?? DateTimeOffset.UtcNow), []);
            }
            _devices = [.. _saved.Devices];
            using var certificate = LoadCertificate();
            if (!certificate.HasPrivateKey) throw new InvalidDataException();
            if (!File.Exists(_path)) Save();
        }
        catch
        {
            if (_saved?.Certificate != null) CryptographicOperations.ZeroMemory(_saved.Certificate);
            _lease.Dispose();
            throw new IOException("Saved receiver identity could not be opened. Restore the original Windows user trust data.");
        }
    }

    internal X509Certificate2 LoadCertificate() => LoadCertificate(_saved.Certificate);

    private static X509Certificate2 LoadCertificate(byte[] pfx) => X509CertificateLoader.LoadPkcs12(pfx, null,
        OperatingSystem.IsWindows() ? X509KeyStorageFlags.UserKeySet : X509KeyStorageFlags.EphemeralKeySet);

    internal X509Certificate2 RenewIdentity()
    {
        var replacement = new Saved(2, NewCertificate(DateTimeOffset.UtcNow), []);
        X509Certificate2? certificate = null;
        try
        {
            certificate = LoadCertificate(replacement.Certificate);
            Save(replacement);
        }
        catch
        {
            certificate?.Dispose();
            CryptographicOperations.ZeroMemory(replacement.Certificate);
            throw;
        }
        CryptographicOperations.ZeroMemory(_saved.Certificate);
        _saved = replacement;
        _devices.Clear();
        return certificate;
    }

    internal Device Enroll(string? name = null)
    {
        if (_devices.Count >= 32) throw new InvalidDataException("Trusted-phone limit reached. Forget trusted phones on the PC.");
        var device = new Device(Wire.Token(), Wire.Token(), FriendlyName(name));
        _devices.Add(device);
        try { Save(); } catch { _devices.Remove(device); throw; }
        return device;
    }

    internal void RememberName(string id, string? name)
    {
        int index = _devices.FindIndex(d => Wire.EqualToken(d.Id, id));
        if (index < 0) return;
        var previous = _devices[index]; string clean = FriendlyName(name);
        if (previous.Name == clean) return;
        _devices[index] = previous with { Name = clean };
        try { Save(); } catch { _devices[index] = previous; throw; }
    }

    internal bool Contains(string id) => _devices.Any(d => Wire.EqualToken(d.Id, id));
    internal bool Verify(string id, string nonce, string pin, string proof)
    {
        var device = _devices.FirstOrDefault(d => Wire.EqualToken(d.Id, id));
        return device != null && ValidToken(proof) && Wire.EqualToken(Proof(device.Secret, id, nonce, pin), proof);
    }

    internal bool Revoke(string id)
    {
        int index = _devices.FindIndex(d => Wire.EqualToken(d.Id, id));
        if (index < 0) return false;
        var device = _devices[index]; _devices.RemoveAt(index);
        try { Save(); } catch { _devices.Insert(index, device); throw; }
        return true;
    }

    internal void ForgetAll()
    {
        Device[] before = _devices.ToArray();
        _devices.Clear();
        try { Save(); } catch { _devices.AddRange(before); throw; }
    }

    internal static string Proof(string secret, string device, string nonce, string pin)
    {
        if (!ValidToken(secret) || !ValidToken(device) || !ValidToken(nonce) ||
            pin.Length != 64 || pin.Any(c => !Uri.IsHexDigit(c))) throw new InvalidDataException("Invalid authentication data");
        byte[] key = Convert.FromBase64String(secret.Replace('-', '+').Replace('_', '/') + "=");
        try
        {
            byte[] bytes = Encoding.UTF8.GetBytes($"DriveBench reconnect v2\n{pin.ToLowerInvariant()}\n{device}\n{nonce}");
            return Convert.ToBase64String(HMACSHA256.HashData(key, bytes)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    private void Save() => Save(_saved with { Devices = _devices.ToArray() });

    private void Save(Saved record)
    {
        byte[] plain = JsonSerializer.SerializeToUtf8Bytes(record);
        byte[] encrypted;
        try { encrypted = _protect(plain); }
        finally { CryptographicOperations.ZeroMemory(plain); }
        string temporary = _path + ".tmp";
        try
        {
            using (var output = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None,
                4096, FileOptions.WriteThrough))
            {
                output.Write(encrypted);
                output.Flush(flushToDisk: true);
            }
            File.Move(temporary, _path, overwrite: true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    private static bool ValidToken(string? text) =>
        text is { Length: 43 } && text.All(c => c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '_' or '-');

    internal static byte[] NewCertificate(DateTimeOffset issuedAt)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=DriveBench local receiver", key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new("1.3.6.1.5.5.7.3.1") }, true));
        using var certificate = request.CreateSelfSigned(issuedAt.AddDays(-1), issuedAt.AddYears(1));
        return certificate.Export(X509ContentType.Pfx);
    }

    public void Dispose()
    {
        CryptographicOperations.ZeroMemory(_saved.Certificate);
        _devices.Clear();
        _lease.Dispose();
    }

    private static class UserProtection
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct Blob { public int Length; public IntPtr Data; }
        [DllImport("crypt32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CryptProtectData(ref Blob input, string? description, IntPtr entropy,
            IntPtr reserved, IntPtr prompt, int flags, out Blob output);
        [DllImport("crypt32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CryptUnprotectData(ref Blob input, IntPtr description, IntPtr entropy,
            IntPtr reserved, IntPtr prompt, int flags, out Blob output);
        [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr memory);

        internal static byte[] Transform(byte[] bytes, bool protect)
        {
            var input = new Blob { Length = bytes.Length, Data = Marshal.AllocHGlobal(bytes.Length) };
            Blob output = default;
            try
            {
                Marshal.Copy(bytes, 0, input.Data, bytes.Length);
                bool success = protect
                    ? CryptProtectData(ref input, null, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 1, out output)
                    : CryptUnprotectData(ref input, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 1, out output);
                if (!success) throw new Win32Exception(Marshal.GetLastWin32Error());
                byte[] result = new byte[output.Length];
                Marshal.Copy(output.Data, result, 0, output.Length);
                return result;
            }
            finally
            {
                Marshal.Copy(new byte[input.Length], 0, input.Data, input.Length);
                Marshal.FreeHGlobal(input.Data);
                if (output.Data != IntPtr.Zero)
                {
                    Marshal.Copy(new byte[output.Length], 0, output.Data, output.Length);
                    LocalFree(output.Data);
                }
            }
        }
    }
}
