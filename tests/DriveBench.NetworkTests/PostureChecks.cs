using System.Net;
using DriveBench.Transport;

internal static class PostureChecks
{
    internal static async Task Run()
    {
        AdmissionContract();
        var output = new FakeOutput();
        await using var receiver = new RemoteReceiver(output);
        receiver.Start(IPAddress.Loopback, 0, 0);
        string Invite() => receiver.OpenPairing(IPAddress.Loopback)!.Value.Text.Split("token=")[1];
        await using (var phone = await TestPhone.Connect(receiver, Invite(), false, automatic: true, posture: true))
        {
            Check(phone.PostureSupported, "authenticated capability negotiated");
            phone.Gyro = true;
            phone.AutoActivate = true;
            await phone.Wait(() => phone.Armed, "ordinary gyro activation");
            phone.AutoActivate = false;
            phone.Steering = 8192;
            phone.Throttle = ushort.MaxValue;
            await phone.Wait(() => output.Report.Throttle == 255, "active pedal");
            uint active = phone.Epoch;
            phone.PostureCommand("posture-stop");
            await phone.Wait(() => phone.PostureSuspended && phone.Epoch == active + 1, "confirmed posture suspension");
            Check(output.Report.IsNeutral && !receiver.View.Armed && !receiver.View.Recovering, "posture release neutralizes output without freshness recovery");
            phone.Throttle = 0;
            phone.Steering = -8192;
            phone.SendPostureProof = true;
            ulong previous = receiver.View.AcceptedSequence;
            await phone.Wait(() => receiver.View.AcceptedSequence > previous, "Receiver admits an authenticated posture sample");
            phone.PostureCommand("posture-arm", active);
            await phone.Wait(() => phone.Acknowledged == 3, "obsolete epoch rejected");
            Check(!phone.Armed && output.Report.IsNeutral, "old epoch cannot restore steering");
            phone.PostureCommand("posture-arm");
            await phone.Wait(() => phone.Armed && output.Report.Steering == -8192, "nonzero steering after the Receiver grants a new epoch");
            Check(output.Report.Throttle == 0 && output.Report.Brake == 0 && !output.Report.Start, "neutral pedals and no Menu pulse");
        }
        await TestPhone.WaitForReceiverControlWorkers(receiver);
        await using var legacy = await TestPhone.Connect(receiver, Invite(), false, automatic: true);
        Check(!legacy.PostureSupported, "legacy Android does not negotiate posture");
        legacy.AutoActivate = true;
        await legacy.Wait(() => legacy.Armed, "legacy automatic activation against the new Receiver");
        Console.WriteLine("PASS authenticated posture capability, neutral barrier, mixed-version activation and nonzero restoration");
    }

    private static void AdmissionContract()
    {
        const long now = 1_000_000;
        var input = new Admission();
        Check(input.Clock.Observe(now, now, now, now), "valid clock");
        Check(!input.SuspendPosture(1, now, true), "unarmed session cannot suspend posture");
        var sample = new InputPacket(14, 12, 1, now, now, 1, 0, 0, 0, 0, 0);
        Check(input.Accept(sample, 12, now, out _) && input.Arm(true, now, true), "ordinary neutral arm");
        Check(input.SuspendPosture(2, now + 1, true), "active gyro can suspend");
        Check(!input.Expire(now + 2_000_000) && input.PostureSuspended, "no short recovery deadline");
        long later = now + 2_002_000;
        Check(input.Clock.Observe(later, later, later, later), "maintain sync while flat");
        var proof = sample with { Flags = 142, Epoch = 3, Sequence = 2, SentUs = later, SampleUs = later };
        Check(!input.Accept(proof with { Session = 11 }, 12, later, out _), "old session rejected");
        Check(!input.Accept(proof with { Epoch = 2 }, 12, later, out _), "old epoch rejected");
        Check(input.Accept(proof, 12, later, out _), "fresh marked proof accepted");
        Check(input.LastNeutralUs == 0 && !input.Arm(true, later, true), "a posture proof never grants ordinary arm");
        Check(!input.ReacquirePosture(3, later, false), "Host neutral barrier remains authoritative");
        Check(!input.ReacquirePosture(3, later + 51_000, true), "stale proof cannot grant");
        input.InvalidateNeutral(later + 51_000);
        Check(!input.ReacquirePosture(3, later + 51_000, true), "Host replacement invalidates posture authority");
    }

    private static void Check(bool value, string assertion)
    {
        if (!value) throw new InvalidOperationException(assertion);
    }
}
