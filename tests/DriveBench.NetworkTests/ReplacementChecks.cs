using System.Net;
using DriveBench.Transport;

internal static partial class StatusDeliveryChecks
{
    public static async Task Replacement()
    {
        foreach (bool recovering in new[] { false, true })
        {
            var slot = new OutputSlot();
            await using var first = await Fixture.Connect(false, pauseStatus: !recovering, useMailbox: !recovering);
            var old = first.Bridge;
            slot.Replace(old);
            await using var receiver = new RemoteReceiver(slot);
            receiver.Start(IPAddress.Loopback, 0, 0);
            string token = receiver.OpenPairing(IPAddress.Loopback)!.Value.Text.Split("token=")[1];
            await using var phone = await TestPhone.Connect(receiver, token, false, buttonVersion: 2,
                automatic: true, digital: true);
            phone.Gyro = recovering;
            phone.AutoActivate = true;
            await phone.Wait(() => phone.Armed, "initial grant");
            phone.AutoActivate = false;
            phone.Throttle = ushort.MaxValue;
            phone.UseDigital = true;
            await phone.Wait(() => first.Output.Status.Report.ButtonMask != 0 && first.Output.Status.Report.Throttle == 255, "movement and horn");
            phone.SendInput = !recovering;
            if (recovering) await phone.Wait(() => receiver.View.Recovering, "recovery challenge");
            uint epoch = receiver.View.Epoch;
            old.Interrupted += reason => receiver.OutputHostInterrupted(old, reason, "test");
            first.StallIdle = true;
            first.StallOutput = true;
            await first.Wait(() => first.Interrupted, "watchdog fault");
            first.ReleaseStall.Set();
            await phone.Wait(() => !phone.Armed && phone.Epoch > epoch || phone.Terminal, "output release");
            Check(!phone.Terminal && !receiver.View.ControlsInterrupted && receiver.View.Connected &&
                !receiver.View.Armed && !receiver.View.Recovering && !old.Ready,
                "controller loss must release controls without ending TLS");
            phone.SendInput = false;
            Check(receiver.TryPrepareOutputRecovery(() => slot.Replace(null)), "detach");
            await using var next = await Fixture.Connect(false, pauseStatus: recovering, useMailbox: recovering);
            receiver.InstallOutput(next.Bridge);
            await phone.Wait(() => phone.Ready && next.Bridge.CanArm, "new neutral");
            long previous = phone.Acknowledged;
            phone.Arm();
            await phone.Wait(() => phone.Acknowledged > previous, "old proof denied");
            Check(!phone.Armed && next.Output.Status.Report.IsNeutral, "no old input");
            phone.UseDigital = false;
            phone.Throttle = 0;
            phone.AutoActivate = true;
            phone.SendInput = true;
            await phone.Wait(() => phone.Armed, "automatic activation from fresh proof");
            receiver.OutputHostInterrupted(old, "late failure", "obsolete");
            phone.Throttle = 32768;
            await phone.Wait(() => next.Output.Status.Report.Throttle == 128, "new input");
            Check(!phone.Terminal && receiver.View.Armed, "obsolete fault reached new Host");
            receiver.DisconnectPhone();
            await phone.Wait(() => phone.Terminal && next.Output.Status.Report.IsNeutral, "intentional disconnect");
            Console.WriteLine($"PASS TLS V5 replacement, recovering={recovering}, fresh reactivation and disconnect");
        }
    }
}
