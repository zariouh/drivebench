using System.Runtime.InteropServices;
using DriveBench.Core;
using Nefarius.ViGEm.Client;
using Nefarius.ViGEm.Client.Targets;
using Nefarius.ViGEm.Client.Targets.Xbox360;

namespace DriveBench.Host;

internal interface IBackend : IDisposable
{
    bool Real { get; }
    void Submit(PadReport report);
    bool ReadbackMatches(PadReport report);
    ControllerVerification Observe(PadReport report);
}
internal sealed class DryRun : IBackend
{
    public bool Real => false;
    public void Submit(PadReport report) { }
    public bool ReadbackMatches(PadReport report) => false;
    public ControllerVerification Observe(PadReport report) => new(VerificationKind.DryRun);
    public void Dispose() { }
}
internal sealed class VigemBackend : IBackend
{
#if DB11
    internal InjectionRecording? Timing { get; set; }
#endif
    private readonly ViGEmClient _client;
    private readonly IXbox360Controller _pad;
    private int _playerIndex = -1;
    public bool Real => true;
    public VigemBackend(Action<string>? log = null)
    {
        _client = new ViGEmClient();
        try
        {
            _pad = _client.CreateXbox360Controller();
            _pad.FeedbackReceived += OnControllerFeedback;
            _pad.AutoSubmitReport = false;
            _pad.Connect();
            try
            {
                Submit(default);
                var last = ControllerStartup.Verify(() => Observe(default), MirrorEnumerationAxes,
                    () => Submit(default), TimeSpan.FromSeconds(8), log);
                if (last.Kind != VerificationKind.Match)
                    throw new ControllerInitializationException($"Neutral verification failed: {last}");
            }
            catch
            {
                _pad.FeedbackReceived -= OnControllerFeedback;
                try { Submit(default); }
                finally { _pad.Disconnect(); }
                throw;
            }
        }
        catch { _client.Dispose(); throw; }
    }
    private void MirrorEnumerationAxes(ControllerVerification observation)
    {
        if (observation.PlayerIndex != Volatile.Read(ref _playerIndex))
            throw new ControllerInitializationException("Controller slot changed during initialization");
        var state = observation.Observed!.Value;
        _pad.ResetReport();
        _pad.SetAxisValue(Xbox360Axis.LeftThumbX, state.LeftX);
        _pad.SetAxisValue(Xbox360Axis.LeftThumbY, state.LeftY);
        _pad.SetAxisValue(Xbox360Axis.RightThumbX, state.RightX);
        _pad.SetAxisValue(Xbox360Axis.RightThumbY, state.RightY);
        _pad.SubmitReport();
    }

    public void Submit(PadReport report)
    {
        _pad.ResetReport();
        _pad.SetAxisValue(Xbox360Axis.LeftThumbX, report.Steering);
        _pad.SetSliderValue(Xbox360Slider.LeftTrigger, report.Brake);
        _pad.SetSliderValue(Xbox360Slider.RightTrigger, report.Throttle);
        _pad.SetButtonsFull(report.ButtonMask);
#if DB11
        var timing = Timing;
        if (timing != null) timing.DriverEnterUs = LatencyTrace.NowUs;
#endif
        _pad.SubmitReport();
#if DB11
        if (timing != null) timing.DriverReturnUs = LatencyTrace.NowUs;
#endif
    }
    // ViGEm.NET 1.21.256 assigns UserIndex from this same callback. Reading the
    // property before the first notification throws on every output report.
    private void OnControllerFeedback(object sender, Xbox360FeedbackReceivedEventArgs feedback) =>
        Volatile.Write(ref _playerIndex, feedback.LedNumber);

    public bool ReadbackMatches(PadReport report) => Observe(report).Kind == VerificationKind.Match;

    private static readonly Func<int, (int Error, ObservedController State)> ReadNativeState = ReadXInput;

    public ControllerVerification Observe(PadReport report)
    {
        int index = Volatile.Read(ref _playerIndex);
        var result = ControllerVerification.Read(index, report, ReadNativeState);
        // A notification can update the controller slot while the read is in flight.
        return index == Volatile.Read(ref _playerIndex) ? result : new(VerificationKind.PlayerIndexPending);
    }

    private static (int Error, ObservedController State) ReadXInput(int index)
    {
        uint error = XInputGetState((uint)index, out var state);
        var pad = state.Gamepad;
        return (unchecked((int)error), new(pad.Buttons, pad.LeftTrigger, pad.RightTrigger,
            pad.LeftX, pad.LeftY, pad.RightX, pad.RightY, state.PacketNumber));
    }
    public void Dispose()
    {
        _pad.FeedbackReceived -= OnControllerFeedback;
        try { Submit(default); } finally { try { _pad.Disconnect(); } finally { _client.Dispose(); } }
    }
    [StructLayout(LayoutKind.Sequential)] private struct Gamepad
    { public ushort Buttons; public byte LeftTrigger, RightTrigger; public short LeftX, LeftY, RightX, RightY; }
    [StructLayout(LayoutKind.Sequential)] private struct State { public uint PacketNumber; public Gamepad Gamepad; }
    [DllImport("xinput1_4.dll", EntryPoint = "XInputGetState")] private static extern uint XInputGetState(uint index, out State state);
}
