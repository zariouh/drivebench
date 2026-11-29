using DriveBench.Core;

int passed = 0;
void Test(string name, Action action) { action(); passed++; Console.WriteLine("PASS " + name); }
void Check(bool value) { if (!value) throw new Exception("Assertion failed"); }
const long frequency = 1_000_000;
InputFrame F(ulong seq, long now, bool armed, PadReport report, uint epoch = 1) => new(seq, now, now + 200_000, epoch, armed, report);
InputLease ArmedLease()
{
    var x = new InputLease(frequency); Check(x.Accept(F(1, 0, false, default), 0));
    Check(x.Accept(F(2, 1, true, new(100, 255, 200)), 1)); return x;
}
Test("input wire round-trip and fixed width", () => { var f = F(42, 100, true, new(-32767, 128, 255), 12); Check(f.Encode().Length == 40 && InputFrame.Decode(f.Encode()) == f); });
Test("status wire round-trip", () => { var s = new HostStatus(123, 42, 9, new(32767, 255, 2), LeaseState.Armed, true, true); Check(HostStatus.Decode(s.Encode()) == s); });
Test("reject malformed frame", () => { var b = F(1, 1, false, default).Encode(); b[6] = 1; try { InputFrame.Decode(b); throw new Exception("Accepted"); } catch (InvalidDataException) { } });
Test("reject malformed status", () => { var b = new HostStatus().Encode(); b[39] = 1; try { HostStatus.Decode(b); throw new Exception("Accepted"); } catch (InvalidDataException) { } });
Test("arming requires an explicit neutral epoch", () => { var l = new InputLease(frequency); Check(!l.Accept(F(1, 0, true, new(0, 0, 255)), 0)); });
Test("separate full brake and full throttle", () => { var l = ArmedLease(); Check(l.Accept(F(3, 2, true, new(0, 255, 255)), 2)); Check(l.Sample(3) == new PadReport(0, 255, 255)); });
Test("deadline exact boundary is neutral and latched", () => { var l = ArmedLease(); Check(!l.Sample(200_000).IsNeutral); Check(l.Sample(200_001).IsNeutral && l.State == LeaseState.Expired); });
Test("late fresh heartbeat cannot hide expired prior lease", () => { var l = ArmedLease(); Check(!l.Accept(F(3, 210_000, true, new(0, 0, 255)), 210_000)); Check(l.Sample(210_001).IsNeutral); });
Test("old epoch cannot rearm after expiry", () => { var l = ArmedLease(); l.Sample(300_000); Check(!l.Accept(F(3, 300_001, false, default), 300_001)); });
Test("new neutral epoch and deliberate arm recover", () => { var l = ArmedLease(); l.Sample(300_000); Check(l.Accept(F(3, 300_001, false, default, 2), 300_001)); Check(l.Accept(F(4, 300_002, true, new(0, 0, 100), 2), 300_002)); });
Test("reordered input does not overwrite brake", () => { var l = ArmedLease(); Check(l.Accept(F(4, 3, true, new(0, 255, 0)), 3)); Check(!l.Accept(F(3, 2, true, new(0, 0, 255)), 4)); Check(l.Sample(5).Brake == 255); });
Test("stale frame rejected without renewal", () => { var l = ArmedLease(); Check(!l.Accept(F(3, 3, true, new(0, 0, 255)), 250_000)); Check(l.Sample(250_000).IsNeutral); });
Test("future sender clock rejected", () => { var l = ArmedLease(); Check(!l.Accept(F(3, 10, true, default), 9)); });
Test("oversized lease rejected", () => { var l = ArmedLease(); Check(!l.Accept(new(3, 2, 200_003, 1, true, default), 2)); });
Test("nonneutral disarm rejected", () => { var l = ArmedLease(); Check(!l.Accept(F(3, 3, false, new(0, 0, 255), 2), 3)); });
Test("disconnect releases and blocks further reports", () => { var l = ArmedLease(); l.Disconnect(); Check(l.Sample(5).IsNeutral && !l.Accept(F(4, 6, false, default, 2), 6)); });
Test("quantization clamps and keeps endpoints", () => { Check(PadReport.FromPercent(-200, 150, -1) == new PadReport(-32767, 255, 0)); });
Test("nonfinite values rejected", () => { try { PadReport.FromPercent(double.NaN, 0, 0); throw new Exception("Accepted"); } catch (ArgumentOutOfRangeException) { } });
Test("reported sequence is the one actually submitted", () => { var l = ArmedLease(); ulong sampled = l.CurrentSequence; Check(l.Accept(F(3, 2, true, new(0,255,0)), 2)); l.Submitted(sampled); Check(l.LastAppliedSequence == 2); });
Test("zero epoch and forbidden negative endpoint rejected", () => { var l = ArmedLease(); Check(!l.Accept(F(3, 3, true, default, 0),3)); Check(!l.Accept(F(4, 4, true,new(short.MinValue,0,0)),4)); });
Test("many reordered/replayed frames preserve freshness and expiry", () => { var l = ArmedLease(); for(ulong n=3;n<10003;n++){long now=(long)n*100; Check(l.Accept(F(n,now,true,new((short)(n%30000),0,200)),now)); Check(!l.Accept(F(n-1,now,true,new(0,255,0)),now));} Check(l.Sample(1_300_000).IsNeutral); });
Console.WriteLine($"{passed} checks passed.");
