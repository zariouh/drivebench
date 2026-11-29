using DriveBench.Core;
using DriveBench.Transport;

static class HoldPolicyChecks
{
    public static int Run()
    {
        int checks=0;
        void Check(bool value,string name) { if(!value) throw new Exception("FAIL: "+name);checks++;Console.WriteLine("PASS "+name); }
        byte[] key=Enumerable.Range(0,32).Select(i=>(byte)i).ToArray();
        var admission=new Admission { RecoveryEnabled=true };
        admission.Clock.Observe(1_000_000,900_500,900_600,1_001_100);
        ulong sequence=0; long at=1_010_000;
        InputPacket Packet(long now,ushort flags,short steer,ushort throttle) =>
            new(flags,7,++sequence,now-100_000,now-100_000,admission.Epoch,steer,0,throttle,0,0);
        bool Admit(InputPacket p,long now,out long until) {
            until=0;
            return InputPacket.TryDecode(p.Encode(key),key,out var authenticated) && admission.Accept(authenticated,7,now,out until);
        }
        var neutral=Packet(at,2,0,0);
        if(!Admit(neutral,at,out _) || !admission.Arm(false,at+1000,true)) throw new Exception("hold setup");
        var lease=new InputLease(1_000_000);uint hostEpoch=1;ulong hostSequence=0;
        if(!lease.Accept(new(++hostSequence,at,at+200_000,hostEpoch,false,default),at)) throw new Exception("Host setup");
        var held=new PadReport(16000,0,255);
        at+=2000;var p=Packet(at,3,16000,65535);
        if(!Admit(p,at,out long deadline) || !lease.Accept(new(++hostSequence,at,deadline,hostEpoch,true,p.Report),at)) throw new Exception("hold setup input");
        uint networkEpoch=admission.Epoch;
        bool continuous=true;
        // Similar repeated good/bad pattern to the user's run. Test the actual admission
        // and independent Host lease, not just a displayed recovery counter.
        for(int cycle=0;cycle<20;cycle++)
        {
            long priorDeadline=deadline;
            for(long t=at+10_000;t<=at+150_000;t+=10_000)
                continuous &= !admission.Expire(t) && admission.Armed && lease.Sample(t)==held;
            at+=150_000;
            var late=Packet(at-60_000,3,-16000,0);
            continuous &= !Admit(late,at,out _) && admission.LastRejection=="PacketAge" && admission.DeadlineUs==priorDeadline && lease.Sample(at)==held;
            p=Packet(at,3,16000,65535);
            continuous &= Admit(p,at,out deadline) && deadline<=at+200_000 &&
                lease.Accept(new(++hostSequence,at,deadline,hostEpoch,true,p.Report),at) &&
                admission.Epoch==networkEpoch && admission.RecoveryCount==0 && lease.Sample(at)==held;
        }
        Check(continuous,"twenty150ms gaps keep steering/throttle continuous through admission and independent Host, without rearm");
        long lastDeadline=deadline;
        Check(lease.Sample(lastDeadline-1)==held && admission.Armed,"held command remains active immediately before its original200ms source deadline");
        Check(admission.Expire(lastDeadline) && admission.Recovering && lease.Sample(lastDeadline).IsNeutral,
            "both network authority and independent Host neutralize at the exact absolute source deadline");
        at=lastDeadline+10_000;p=Packet(at,3,0,0); // Finger released during a longer outage.
        Check(Admit(p,at,out deadline) && admission.Armed && p.Report.IsNeutral,
            "fresh released controls after expiry recover to released state, never the pre-gap throttle");
        hostEpoch++;
        Check(lease.Accept(new(++hostSequence,at,at+200_000,hostEpoch,false,default),at) &&
            lease.Accept(new(++hostSequence,at+1,deadline,hostEpoch,true,p.Report),at+1) && lease.Sample(at+2).IsNeutral,
            "new Host neutral epoch restores latest released state without replaying old controls");
        at+=20_000;p=Packet(at,3,16000,65535);Admit(p,at,out deadline);
        lease.Accept(new(++hostSequence,at,deadline,hostEpoch,true,p.Report),at);
        at+=80_000;p=Packet(at,19,0,0);
        Check(!Admit(p,at,out _) && !admission.Armed && !admission.Recovering,
            "authenticated Stop cancels driving during hold rather than waiting200ms");
        hostEpoch++;lease.Accept(new(++hostSequence,at,at+200_000,hostEpoch,false,default),at);
        Check(lease.Sample(at).IsNeutral,"explicit Stop immediately clears the independent output lease");
        var cap=new InputLease(1_000_000);
        cap.Accept(new(1,0,200_000,1,false,default),0);
        Check(!cap.Accept(new(2,1,200_002,1,true,held),1),"Host refuses any frame that exceeds the approved200ms maximum");
        return checks;
    }
}
