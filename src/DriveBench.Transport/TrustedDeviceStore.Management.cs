namespace DriveBench.Transport;

public sealed partial class TrustedDeviceStore
{
    // Application-owned mode. The listener borrows the installation lease and uses
    // this as its existing session gate. No additional lock on the input path.
    internal readonly object Gate = new();
    private RemoteReceiver? _attached;
    private long _revision;
    private string? _recent;

    public RemoteReceiver CreateListener(IOutputOwner output) =>
        new(output, this, borrowTrust: true);

    internal System.Security.Cryptography.X509Certificates.X509Certificate2 Attach(RemoteReceiver receiver)
    {
        lock (Gate)
        {
            ObjectDisposedException.ThrowIf(!_lease.CanRead, this);
#if NATIVE_EXPERIMENT
            if (_native != null) throw new InvalidOperationException("Native lease still active.");
#endif
            if (_attached != null) throw new InvalidOperationException("Previous listener is still retiring.");
            var certificate = _initialCertificate ?? LoadCertificate();
            _initialCertificate = null;
            _attached = receiver;
            return certificate;
        }
    }

    internal void Detach(RemoteReceiver receiver, bool dispose)
    {
        lock (Gate)
        {
            if (!ReferenceEquals(_attached, receiver)) return;
            _attached = null;
            if (dispose) Dispose();
        }
    }

    internal void Authenticated(string id)
    {
        _recent = id;
        _revision++; // Even a rapid connect/disconnect invalidates a pending confirmation.
    }

    public sealed record Review(long Revision, Phone[] Phones, string? ProtectedId, bool Connected);

    public long Revision => Volatile.Read(ref _revision);

    public Review ReviewPhones()
    {
        lock (Gate)
            return new(_revision, Phones, _recent, _attached?.HasActivePhone == true
#if NATIVE_EXPERIMENT
                || _native?.Connected == true
#endif
            );
    }

    public bool RenamePhone(long revision, string id, string? nickname)
    {
        lock (Gate) return CanEdit(revision) && Rename(id, nickname);
    }

    public bool ForgetPhone(long revision, string id) => Remove(revision, [id], protectRecent: false);

    public bool ForgetAllPhones(long revision)
    {
        lock (Gate)
        {
            if (!CanEdit(revision)) return false;
            ForgetAll();
            _attached?.InvalidateInvitation();
#if NATIVE_EXPERIMENT
            _native?.RevokeInvitation?.Invoke();
#endif
            return true;
        }
    }

    public bool ForgetSelected(long revision, IReadOnlyCollection<string> ids, bool includeRecent = false) =>
        Remove(revision, ids, protectRecent: !includeRecent);

    private bool Remove(long revision, IReadOnlyCollection<string> ids, bool protectRecent)
    {
        lock (Gate) return CanEdit(revision) && RevokeSelected(protectRecent ? _recent : null, ids);
    }

    private bool CanEdit(long revision) =>
#if NATIVE_EXPERIMENT
        _native?.Connected != true &&
#endif
        _lease.CanRead && revision == _revision && _attached?.HasActivePhone != true;
}
