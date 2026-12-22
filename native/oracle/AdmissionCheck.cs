using DriveBench.Transport;
using System.Diagnostics;

static class AdmissionCheck
{
    public static void Run(){
        var key=Enumerable.Repeat((byte)1,32).ToArray();
        var admission=new Admission{RecoveryEnabled=true};
        for(long t=990000;t<=997000;t+=1000) admission.Clock.Observe(t,t,t,t+200);
        while(Console.ReadLine() is string line){
            var args=line.Split(' ');
            long now=long.Parse(args[0]);
            var bytes=Convert.FromHexString(args[1]);
            bool accepted=InputPacket.TryDecode(bytes,key,out var p)&&admission.Accept(p,7,now,out _);
            if(accepted&&!p.Armed&&!admission.Arm(false,now,true))throw new InvalidOperationException();
            Console.WriteLine($"{(accepted?1:0)} {admission.Epoch} {admission.DeadlineUs} {(admission.Armed?1:0)} {(admission.Recovering?1:0)}");
        }
    }
}
