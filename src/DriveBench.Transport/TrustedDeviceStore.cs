using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;

namespace DriveBench.Transport;

/// <summary>Cold-path, user-protected installation identity and bounded trusted-phone registry.</summary>
public sealed partial class TrustedDeviceStore : IDisposable
{
    internal sealed record Device(string Id, string Secret, string? Name = null, string? Nickname = null);
    public sealed record Phone(string Id, string Name, string? Nickname = null);
    internal Phone[] Phones => Describe(_devices);
    private static Phone[] Describe(IEnumerable<Device> devices) =>
        devices.Select(d => new Phone(d.Id, FriendlyName(d.Name), CleanName(d.Nickname))).ToArray();

    private static string UserDirectory => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "DriveBench", "trust");

    // The writer replaces the file atomically. A read-only snapshot never acquires the
    // installation lease, generates an identity, or reads the in-progress temporary file.
    public static Phone[] ReadUserPhones()
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        try
        {
            var saved = ReadSaved(Path.Combine(UserDirectory, "trusted-devices.bin"),
                data => UserProtection.Transform(data, protect: false));
            try { return Describe(saved.Devices); }
            finally { CryptographicOperations.ZeroMemory(saved.Certificate); }
        }
        catch (FileNotFoundException) { return []; }
        catch (DirectoryNotFoundException) { return []; }
    }
    internal static string FriendlyName(string? name) => CleanName(name) ?? "Previously paired phone";
    private static string? CleanName(string? name) => new string((name ?? "").Where(c => !char.IsControl(c) &&
        char.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.Format).Take(48).ToArray()).Trim() is { Length: > 0 } clean ? clean : null;
    private sealed record Saved(int Version, byte[] Certificate, Device[] Devices);
    private readonly string _path;
    private readonly Func<byte[], byte[]> _protect;
    private readonly FileStream _lease;
    private Saved _saved;
    // Transfer the validated key handle to the first listener under Gate.
    private X509Certificate2? _initialCertificate;
    private readonly List<Device> _devices;

    public static TrustedDeviceStore OpenUserStore() => OpenUserStore(UserDirectory);

    internal static TrustedDeviceStore OpenUserStore(string directory)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Windows user protection is required");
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
            bool creating = false;
            try { _saved = ReadSaved(_path, unprotect); }
            catch (FileNotFoundException)
            {
                // File.Exists also returns false on access errors. Only a missing file
                // is a first installation, and creation must never replace another identity.
                creating = true;
                _saved = new(2, NewCertificate(issuedAt ?? DateTimeOffset.UtcNow), []);
            }
            _devices = [.. _saved.Devices];
            _saved = _saved with { Devices = [] }; // Do not retain a second, stale copy after revocation.
            _initialCertificate = LoadCertificate();
            if (!_initialCertificate.HasPrivateKey) throw new InvalidDataException();
            if (creating) Save(_saved, overwrite: false);
        }
        catch
        {
            _initialCertificate?.Dispose();
            if (_saved?.Certificate != null) CryptographicOperations.ZeroMemory(_saved.Certificate);
            _lease.Dispose();
            throw new IOException("Saved receiver identity could not be opened. Restore the original Windows user trust data.");
        }
    }

    private static Saved ReadSaved(string path, Func<byte[], byte[]> unprotect)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        if (stream.Length is <= 0 or > 65_536) throw new InvalidDataException("Invalid saved phone data.");
        byte[] encrypted = new byte[(int)stream.Length];
        stream.ReadExactly(encrypted);
        byte[] plain = unprotect(encrypted);
        try
        {
            var saved = JsonSerializer.Deserialize<Saved>(plain) ?? throw new InvalidDataException();
            if (saved.Version != 2 || saved.Certificate is not { Length: > 0 and < 16_384 } ||
                saved.Devices is not { Length: <= 32 } ||
                saved.Devices.Any(d => !ValidToken(d.Id) || !ValidToken(d.Secret)) ||
                saved.Devices.Select(d => d.Id).Distinct().Count() != saved.Devices.Length)
            {
                if (saved.Certificate != null) CryptographicOperations.ZeroMemory(saved.Certificate);
                throw new InvalidDataException("Invalid saved phone data.");
            }
            return saved;
        }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }

    internal X509Certificate2 LoadCertificate() => LoadCertificate(_saved.Certificate);

    private static X509Certificate2 LoadCertificate(byte[] pfx) => X509CertificateLoader.LoadPkcs12(pfx, null,
        OperatingSystem.IsWindows() ? X509KeyStorageFlags.UserKeySet : X509KeyStorageFlags.EphemeralKeySet);

    // The original public DER is the permanent pin preimage, even after its
    // use as a TLS leaf ends. Keep the protected database byte-compatible.
    internal X509Certificate2 IssueLeaf(DateTimeOffset now)
    {
        using var anchor = X509CertificateLoader.LoadPkcs12(_saved.Certificate, null,
            X509KeyStorageFlags.EphemeralKeySet | X509KeyStorageFlags.Exportable);
        using var key = anchor.GetECDsaPrivateKey() ?? throw new CryptographicException("Missing PC key");
        byte[] pfx = Issue(key, now, anchor.RawData);
        try { return LoadCertificate(pfx); }
        finally { CryptographicOperations.ZeroMemory(pfx); }
    }

    internal Device Enroll(string? name = null, string? id = null, string? secret = null)
    {
        if (id != null || secret != null)
        {
            if (!ValidToken(id) || !ValidToken(secret)) throw new InvalidDataException("Invalid enrollment identity");
            var existing = _devices.FirstOrDefault(d => Wire.EqualToken(d.Id, id!));
            if (existing != null)
            {
                if (!Wire.EqualToken(existing.Secret, secret!)) throw new InvalidDataException("Enrollment identity conflicts with saved trust");
                RememberName(existing.Id, name);
                return existing;
            }
        }
        if (_devices.Count >= 32) throw new InvalidDataException("Trusted-phone limit reached. Forget trusted phones on the PC.");
        var device = new Device(id ?? Wire.Token(), secret ?? Wire.Token(), FriendlyName(name));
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

    internal bool Rename(string id, string? nickname)
    {
        int index = _devices.FindIndex(d => Wire.EqualToken(d.Id, id));
        if (index < 0) return false;
        var previous = _devices[index];
        var clean = CleanName(nickname);
        if (previous.Nickname == clean) return true;
        _devices[index] = previous with { Nickname = clean };
        try { Save(); } catch { _devices[index] = previous; throw; }
        return true;
    }

    internal bool RevokeSelected(string? keptId, IReadOnlyCollection<string> ids)
    {
        if (ids.Count is < 1 or > 32 || (keptId != null && !Contains(keptId))) return false;
        var selected = ids.ToHashSet(StringComparer.Ordinal);
        if (selected.Count != ids.Count || (keptId != null && selected.Contains(keptId)) || selected.Any(id => !Contains(id))) return false;
        var remaining = _devices.Where(d => !selected.Contains(d.Id)).ToArray();
        Save(_saved with { Devices = remaining });
        _devices.Clear();
        _devices.AddRange(remaining);
        return true;
    }

    internal void ForgetAll()
    {
        Device[] before = _devices.ToArray();
        _devices.Clear();
        try { Save(); } catch { _devices.AddRange(before); throw; }
    }

    internal string? SignUsbEndpoint(string id, string nonce, string pin, string endpoint)
    {
        if (!ValidToken(id) || !ValidToken(nonce)) return null;
        var device = _devices.FirstOrDefault(d => Wire.EqualToken(d.Id, id));
        return device == null ? null : Sign(device.Secret, $"DriveBench USB endpoint v1\n{pin}\n{id}\n{nonce}\n{endpoint}");
    }

    internal static string Proof(string secret, string device, string nonce, string pin)
    {
        if (!ValidToken(secret) || !ValidToken(device) || !ValidToken(nonce) ||
            pin.Length != 64 || pin.Any(c => !Uri.IsHexDigit(c))) throw new InvalidDataException("Invalid authentication data");
        return Sign(secret, $"DriveBench reconnect v2\n{pin.ToLowerInvariant()}\n{device}\n{nonce}");
    }

    private static string Sign(string secret, string message)
    {
        byte[] key = Convert.FromBase64String(secret.Replace('-', '+').Replace('_', '/') + "=");
        try
        {
            byte[] bytes = Encoding.UTF8.GetBytes(message);
            return Convert.ToBase64String(HMACSHA256.HashData(key, bytes)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    private void Save() => Save(_saved with { Devices = _devices.ToArray() });

    private void Save(Saved record, bool overwrite = true)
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
            File.Move(temporary, _path, overwrite);
            _revision++;
            if (_recent != null && !record.Devices.Any(d => d.Id == _recent)) _recent = null;
        }
        catch
        {
            try { File.Delete(temporary); }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException) { }
            throw;
        }
    }

    private static bool ValidToken(string? text) =>
        text is { Length: 43 } && text.All(c => c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '_' or '-');

    internal static byte[] NewCertificate(DateTimeOffset issuedAt)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        return Issue(key, issuedAt, null);
    }

    private static byte[] Issue(ECDsa key, DateTimeOffset issuedAt, byte[]? anchor)
    {
        var request = new CertificateRequest("CN=DriveBench local receiver", key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new("1.3.6.1.5.5.7.3.1") }, true));
        if (anchor != null)
        {
            var names = new SubjectAlternativeNameBuilder();
            names.AddUri(new Uri("urn:drivebench:anchor:" + Convert.ToHexString(anchor)));
            request.CertificateExtensions.Add(names.Build());
        }
        using var certificate = request.CreateSelfSigned(issuedAt.AddDays(-1), issuedAt.AddYears(1));
        return certificate.Export(X509ContentType.Pfx);
    }

    public void Dispose()
    {
        lock (Gate)
        {
#if NATIVE_EXPERIMENT
            if (_native != null) throw new InvalidOperationException("Retire the native listener before closing saved trust.");
#endif
            if (_attached != null) throw new InvalidOperationException("Retire the listener before closing saved trust.");
            CryptographicOperations.ZeroMemory(_saved.Certificate);
            _initialCertificate?.Dispose();
            _initialCertificate = null;
            _devices.Clear();
            _lease.Dispose();
        }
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
