using DriveBench.Core;

namespace DriveBench.Transport;

// Session-owned, serialized by RemoteReceiver. Update is borrowed only until PublishDigital returns.
internal sealed class DigitalAdmission
{
    private readonly uint[] _contacts = new uint[XboxButtons.Count];
    private readonly long[] _taps = new long[XboxButtons.Count], _next = new long[XboxButtons.Count];
    private readonly DigitalFrame _update = new();
    private ulong _sequence;
    private uint _epoch, _generation;
    private ushort _held;
    private long _expiry, _publication;
    private bool _extended, _initialized, _inactive;
    internal static bool Newer(uint value, uint previous) => unchecked(value - previous) is > 0 and < 0x80000000u;

    internal DigitalFrame? Observe(InputPacket p, ReadOnlySpan<byte> bytes, ClockModel clock, long now,
        bool driving, bool menuEligible, RemoteGameButton menu)
    {
        bool digital = bytes.Length == DigitalPacket.Size;
        if (p.Sequence <= _sequence) return null;
        if (!digital && !_extended)
        {
            _sequence = p.Sequence;
            return null;
        }
        if (clock.FreshUntil(p.SentUs, now) == 0) return null;
        _sequence = p.Sequence;
        var result = _update;
        result.Reset();
        if (!digital)
        {
            _extended = false;
            _held = 0;
            result.Cancel = XboxButtons.All;
            return result;
        }

        var input = new DigitalPacket(bytes);
        bool boundary = !_extended || _epoch != p.Epoch;
        if (_initialized && input.Generation != _generation && !Newer(input.Generation, _generation)) return null;
        if (boundary && _initialized && input.Generation == _generation) return null;
        bool global = boundary || input.Generation != _generation;
        if (_initialized)
            for (int i = 0; i < _contacts.Length; i++)
                if (input.Contact(i) != _contacts[i] && !Newer(input.Contact(i), _contacts[i])) return null;

        bool first = !_initialized;
        _initialized = _extended = true;
        _epoch = p.Epoch;
        _generation = input.Generation;
        if (global)
        {
            result.Cancel = XboxButtons.All;
            _held = 0;
        }

        long publication = input.Age == ushort.MaxValue ? 0 : p.SentUs - input.Age;
        long expiry = clock.FreshUntil(publication, now, 50_000);
        if (publication < _publication) expiry = 0;
        // A revised clock estimate cannot give a cached publication a later deadline.
        if (publication == _publication) expiry = Math.Min(expiry, _expiry);
        bool continuous = now < _expiry;
        _publication = Math.Max(_publication, publication);
        _expiry = expiry;
        bool enabled = expiry > now && p.Interactive && !p.Stop && !p.Suspend && !p.PostureProof;
        if (!enabled && !_inactive) result.Cancel = XboxButtons.All;
        for (int i = 0; i < _contacts.Length; i++)
        {
            ushort bit = XboxButtons.Bit(i);
            uint contact = input.Contact(i);
            // A hold begins on an odd serial. Even serials retire the interaction.
            bool edge = (contact & 1) != 0 && (first || contact != _contacts[i]);
            if (contact != _contacts[i]) result.Cancel |= bit;
            _contacts[i] = contact;
            if (enabled && driving && (input.Held & bit) != 0 &&
                (edge || continuous && (_held & bit) != 0))
            {
                result.Held |= bit;
                if (edge) result.Begins |= bit;
            }
            if (i == 4) continue; // Menu uses its shared V4/V5 replay and rate gate below.
            int age = input.Tap(i);
            if (age == ushort.MaxValue) continue;
            long stamp = p.SentUs - age;
            if (stamp <= _taps[i]) continue;
            _taps[i] = stamp;
            long end = clock.FreshUntil(stamp, now);
            if (!enabled || !driving || now < _next[i] || end == 0) continue;
            _next[i] = now + 120_000;
            result.Pulses |= bit;
            result.Until[i] = MonoClock.Ticks(end);
        }
        long tap = input.Tap(4) == ushort.MaxValue ? 0 : p.SentUs - input.Tap(4);
        var command = menu.Observe(p with { GameTapUs = tap }, clock, now, enabled && menuEligible, out long until);
        if (command == GameButtonCommand.Pulse)
        {
            result.Pulses |= XboxButtons.Start;
            result.Until[4] = MonoClock.Ticks(until);
        }
        if (command == GameButtonCommand.Cancel) result.Cancel |= XboxButtons.Start;
        result.Cancel |= (ushort)(_held & ~result.Held);
        _held = result.Held;
        if (_held != 0) result.HoldUntil = MonoClock.Ticks(expiry);
        // No repeated release writes during an unchanged suspended interval.
        if (!enabled && _inactive && !global && command == GameButtonCommand.None) result.Cancel = 0;
        _inactive = !enabled;
        return (result.Cancel | result.Pulses | result.Held) == 0 ? null : result;
    }
}
