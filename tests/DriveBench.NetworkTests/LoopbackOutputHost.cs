using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using DriveBench.Core;
using DriveBench.Transport;

/// <summary>Runs the real HostConnection pump against the real lease protocol over TCP, not a virtual driver.</summary>
internal sealed class LoopbackOutputHost : IAsyncDisposable
{
    private readonly CancellationTokenSource _stop = new();
    private readonly TcpClient _client, _server;
    private readonly NetworkStream _hostStream;
    private readonly object _gate = new();
    private readonly InputLease _lease = new(Stopwatch.Frequency);
    private readonly List<InputFrame> _frames = [];
    private readonly Task[] _tasks;
    private PadReport _report;
    public volatile bool SendStatus = true;
    public volatile bool CompleteOutput = true;
    private long _completed;
    public long LocalCompletion => Interlocked.Read(ref _completed);
    public HostConnection Bridge { get; } = new();
    public PadReport Report { get { lock(_gate) return _report; } }
    public long LastArmedDeadlineUs { get { lock(_gate) return (long)(_frames.Last(f=>f.Armed).DeadlineTicks * (1_000_000d/Stopwatch.Frequency)); } }
    public int ArmedFramesFor(short steering) { lock(_gate) return _frames.Count(f=>f.Armed && f.Report.Steering==steering); }
    private LoopbackOutputHost(TcpClient client,TcpClient server)
    {
        _client=client;_server=server;_client.NoDelay=_server.NoDelay=true;
        _hostStream = _server.GetStream();
        _tasks=[Task.Run(Read),Task.Run(Status)];
    }
    public static async Task<LoopbackOutputHost> Connect(string? tracePipeName = null, HostProgressTrace? progressTrace = null)
    {
        var listener=new TcpListener(IPAddress.Loopback,0);listener.Start();
        var client=new TcpClient();
        try
        {
            await client.ConnectAsync(IPAddress.Loopback,((IPEndPoint)listener.LocalEndpoint).Port);
            var test=new LoopbackOutputHost(client,await listener.AcceptTcpClientAsync());
            try
            {
                await test.Bridge.AttachAsync(test._client.GetStream(),test._stop.Token,tracePipeName, progressTrace: progressTrace);
                await test.Wait(()=>test.Bridge.CanArm,"neutral handshake");
                return test;
            }
            catch { await test.DisposeAsync();throw; }
        }
        catch { client.Dispose();throw; }
        finally { listener.Stop(); }
    }
    private async Task Read()
    {
        byte[] bytes=new byte[InputFrame.Size];
        try
        {
            while(!_stop.IsCancellationRequested)
            {
                await _hostStream.ReadExactlyAsync(bytes,_stop.Token);
                var frame=InputFrame.Decode(bytes);
                lock(_gate) { _frames.Add(frame);_lease.Accept(frame,Stopwatch.GetTimestamp()); }
            }
        }
        catch(Exception ex) when(ex is IOException or OperationCanceledException or ObjectDisposedException) { }
    }
    private async Task Status()
    {
        try
        {
            using var timer=new PeriodicTimer(TimeSpan.FromMilliseconds(4));
            while(await timer.WaitForNextTickAsync(_stop.Token))
            {
                HostStatus status;
                lock(_gate)
                {
                    if (CompleteOutput)
                    {
                        long now=Stopwatch.GetTimestamp();_report=_lease.Sample(now);
                        _lease.Submitted(_lease.State==LeaseState.Armed ? _lease.CurrentSequence : 0);
                        Interlocked.Exchange(ref _completed, now);
                    }
                    status=new(_completed,_lease.LastAppliedSequence,_lease.Epoch,_report,_lease.State,false,true);
                }
                if (SendStatus)
                    await _hostStream.WriteAsync(status.Encode(),_stop.Token);
            }
        }
        catch(Exception ex) when(ex is IOException or OperationCanceledException or ObjectDisposedException) { }
    }
    public async Task Wait(Func<bool> condition,string message)
    {
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while(!condition())
            try { await Task.Delay(1,timeout.Token); }
            catch(OperationCanceledException) { throw new Exception("Bridge test timed out: "+message); }
    }
    public async ValueTask DisposeAsync()
    {
        await Bridge.DisposeAsync();_stop.Cancel();_client.Dispose();_server.Dispose();
        try { await Task.WhenAll(_tasks); } catch(OperationCanceledException) { }
        _stop.Dispose();
    }
}
