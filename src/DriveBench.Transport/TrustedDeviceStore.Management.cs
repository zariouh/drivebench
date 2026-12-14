namespace DriveBench.Transport;

public sealed partial class TrustedDeviceStore
{
    // Application-owned mode. The listener borrows the installation lease and uses
    // this as its existing session gate. No additional lock on the input path.
    private readonly object Gate = new();
    private RemoteReceiver? _attached;
    private long _revision;
    private string? _recent;

    public RemoteReceiver CreateListener(IOutputOwner output, AdmissionTrace? trace = null)
    {
        lock (Gate)
        {
            ObjectDisposedException.ThrowIf(!_lease.CanRead, this);
            if (_attached != null) throw new InvalidOperationException("Previous listener is still retiring.");
            return _attached = new RemoteReceiver(output, this, trace, Gate);
        }
    }

    internal void Detach(RemoteReceiver receiver)
    {
        lock (Gate)
            if (ReferenceEquals(_attached, receiver)) _attached = null;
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
            return new(_revision, Phones, _recent, _attached?.HasActivePhone == true);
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
            return true;
        }
    }

    public bool ForgetSelected(long revision, IReadOnlyCollection<string> ids) =>
        Remove(revision, ids, protectRecent: true);

    private bool Remove(long revision, IReadOnlyCollection<string> ids, bool protectRecent)
    {
        lock (Gate)
        {
            if (!CanEdit(revision) || !RevokeSelected(protectRecent ? _recent : null, ids)) return false;
            _attached?.InvalidateInvitation();
            return true;
        }
    }

    private bool CanEdit(long revision) =>
        _lease.CanRead && revision == _revision && _attached?.HasActivePhone != true;
}
