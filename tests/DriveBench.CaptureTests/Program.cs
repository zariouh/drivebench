using DriveBench.Capture;

int checks=0;
void Check(bool value,string name) { if(!value) throw new Exception("FAIL: "+name);checks++;Console.WriteLine("PASS "+name); }
async Task<bool> Refuses(CaptureSession session) { try { await session.Start();return false; } catch(IOException) { return true; } }
const string name="DriveBench_test";
string observedEmpty=File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"pktmon-empty-windows-22621.txt"));
Check(CaptureSession.EmptyFilters(observedEmpty),"actual uploaded Windows22621 None listing is recognized as empty");
var runner=new FakeCommands();var session=new CaptureSession(runner,"recording",name,runner.Inspect);
await session.Start();
Check(session.OwnsCapture && runner.Started,"successful start records capture ownership");
Check(runner.Calls.Contains("pktmon.exe filter add DriveBench_test -t UDP -p 49173") &&
      runner.Calls.Any(c=>c.Contains("--comp nics --pkt-size 256 --file-size 512 --log-mode circular")),
    "capture is bounded at NICs and scoped to the existing UDP port");
await session.Finish();
Check(!session.OwnsCapture && !runner.Started && runner.Filters.Count==0,"normal stop releases owned capture and sole private filter");
Check(runner.Calls.Any(c=>c.Contains("etl2pcap")) && runner.Calls.Any(c=>c.Contains("--stats-only")),
    "raw capture gets timestamp export and statistics commands");

foreach (string cause in new[] { "enter", "timeout", "cancel", "read error" })
{
    var commands = new FakeCommands();
    using var temporary = new TempCapture();
    var recording = new CaptureSession(commands, temporary.Path, name, commands.Inspect);
    await recording.Start();
    using var token = new CancellationTokenSource();
    var releaseReader = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
    if (cause == "enter") releaseReader.SetResult("");
    if (cause == "read error") releaseReader.SetException(new IOException("console closed"));
    if (cause == "cancel") token.CancelAfter(30);
    try
    {
        await recording.RecordUntil(TimeSpan.FromMilliseconds(cause == "timeout" ? 30 : 1000),
            () => releaseReader.Task.GetAwaiter().GetResult(), token.Token).WaitAsync(TimeSpan.FromSeconds(3));
    }
    catch (OperationCanceledException) when (cause == "cancel") { }
    catch (IOException) when (cause == "read error") { }
    finally
    {
        releaseReader.TrySetResult("");
        File.WriteAllText(Path.Combine(temporary.Path, "capture-info.txt"), cause);
        using var archive = System.IO.Compression.ZipFile.OpenRead(CaptureSession.Package(temporary.Path, recording));
        Check(archive.GetEntry("capture-info.txt") != null, $"{cause} produces an accessible capture ZIP");
    }
    Check(recording.PacketRecords == 1 && !recording.OwnsCapture && commands.Filters.Count == 0 &&
        commands.Calls.Count(c => c == "pktmon.exe stop") == 1, $"{cause} stops and exports exactly once");
}

runner=new(){ActiveLogger=true};session=new(runner,"recording",name,runner.Inspect);
Check(await Refuses(session) && runner.Calls.Count==1,"existing Packet Monitor session is left untouched");
runner=new();runner.Filters.Add("OtherTool");session=new(runner,"recording",name,runner.Inspect);
Check(await Refuses(session) && runner.Filters.SequenceEqual(new[]{"OtherTool"}) && !runner.Mutated,
    "existing global filters prevent capture without clearing or appending filters");
runner=new(){UnknownFilterText=true};session=new(runner,"recording",name,runner.Inspect);
Check(await Refuses(session) && !runner.Mutated,"unrecognized filter listing fails closed");
runner=new(){LogmanExit=5};session=new(runner,"recording",name,runner.Inspect);
Check(await Refuses(session) && !runner.Mutated,"failed active-session check cannot change filters");

runner=new(){StartExit=5};session=new(runner,"recording",name,runner.Inspect);
Check(await Refuses(session) && !session.OwnsCapture && runner.Filters.Count==0 &&
      !runner.Calls.Contains("pktmon.exe stop"),"failed start cleans its filter without stopping an unowned capture");
runner=new(){ConcurrentFilterOnAdd=true};session=new(runner,"recording",name,runner.Inspect);
Check(await Refuses(session) && runner.Filters.Contains("OtherTool") &&
      !runner.Calls.Any(c=>c.StartsWith("pktmon.exe start")) && !runner.Calls.Contains("pktmon.exe filter remove"),
    "changed scope before start prevents capture and preserves foreign filters");

runner=new();session=new(runner,"recording",name,runner.Inspect);await session.Start();runner.Filters.Add("OtherTool");await session.Finish();
Check(!runner.Started && runner.Filters.Count==2 && session.CleanupNote!=null &&
      !runner.Calls.Contains("pktmon.exe filter remove"),"cleanup never clears filters another tool added later");
runner=new(){ExportExit=5};session=new(runner,"recording",name,runner.Inspect);await session.Start();
try { await session.Finish();Check(false,"export failure"); }
catch(IOException) { Check(!session.OwnsCapture && runner.Filters.Count==0,"export failure still stops capture and cleans its exclusive filter"); }
runner=new(){StopExit=5};session=new(runner,"recording",name,runner.Inspect);await session.Start();
try { await session.Finish();Check(false,"stop failure"); }
catch(IOException) { Check(session.OwnsCapture && runner.Filters.Count==1 && !runner.Calls.Any(c=>c.Contains("etl2pcap")),
    "failed stop is not reported as completed or followed by filter removal"); }
runner.StopExit=0;await session.Finish();
Check(!session.OwnsCapture && runner.Filters.Count==0,"an explicit cleanup retry can complete after a stop failure");
runner=new();session=new(runner,"recording",name,runner.Inspect);await session.Finish();
Check(runner.Calls.Count==0,"unused capture cannot stop or clear global state");
Check(CaptureSession.EmptyFilters("Packet Filters:\r\nNo filters.\r\n") &&
      !CaptureSession.EmptyFilters("No filters.\n1 OtherTool UDP") &&
      !CaptureSession.SoleFilter("1 DriveBench_test UDP\n2 OtherTool UDP",name),
    "ambiguous or multiple filter rows cannot authorize a blanket cleanup");
Check(!CaptureSession.EmptyFilters("None") &&
      !CaptureSession.EmptyFilters(observedEmpty+"\n1 OtherTool UDP") &&
      !CaptureSession.EmptyFilters(observedEmpty+"\nUnrecognized extra output"),
    "None is accepted only as the exact empty listing with its header and no other content");
runner=new(){EmptyListing=observedEmpty};session=new(runner,"recording",name,runner.Inspect);
await session.Start();await session.Finish();
Check(!session.OwnsCapture && runner.Filters.Count==0 && runner.Calls.Any(c=>c.StartsWith("pktmon.exe start")),
    "captured Windows empty output reaches start and normal cleanup through the production coordinator");
byte[] emptyPcap=Convert.FromHexString(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"pktmon-zero-packets-windows-22621.hex")).Trim());
using(var stream=new MemoryStream(emptyPcap))
    Check(PcapngReader.Count(stream)==0,"actual uploaded header-only PCAPNG contains no timestamped packet records");
// A minimal little-endian EPB carrying four captured bytes after the real section/interface headers.
var epb=Convert.FromHexString("060000002400000000000000000000000100000004000000040000004452433124000000");
byte[] withPacket=emptyPcap.Concat(epb).ToArray();
using(var stream=new MemoryStream(withPacket)) Check(PcapngReader.Count(stream)==1,"timestamped packet block is distinguished from interface/statistics blocks");
byte[] corrupt=(byte[])withPacket.Clone();corrupt[^1]=1;
try { using var stream=new MemoryStream(corrupt);PcapngReader.Count(stream);Check(false,"bad PCAPNG trailer"); }
catch(InvalidDataException) { Check(true,"corrupt export cannot be reported as a verified recording"); }
runner=new(){PacketRecords=0};session=new(runner,"recording",name,runner.Inspect);await session.Start();
try { await session.Finish();Check(false,"empty export"); }
catch(IOException) { Check(session.PacketRecords==0 && !session.OwnsCapture && runner.Filters.Count==0,
    "successful native export with zero records is a failed recording and still cleans up"); }
runner=new();var pilot=new CaptureSession(runner,"check",name,runner.Inspect);await pilot.Start();await pilot.Finish();
session=new(runner,"recording",name,runner.Inspect);await session.Start();await session.Finish();
Check(pilot.PacketRecords>0 && session.PacketRecords>0 && runner.Filters.Count==0 &&
      runner.Calls.Count(c=>c.StartsWith("pktmon.exe start"))==2,
    "verified recorder check and main recording have separate clean ownership lifecycles");
// Exact native table transcribed from the user's 19:15:24 photo.
const string legacy="Packet Filters:\r\n     # Name                         Protocol Port\r\n     - ----                         -------- ----\r\n     1 DriveBench_10596_check_e...   UDP      49173\r\n";
Check(CaptureSession.KnownLegacyFilter(legacy),"photographed sole legacy filter is recognized exactly");
foreach(var bad in new[]{legacy+"2 OtherTool UDP 49173\n",legacy.Replace("49173","49174"),legacy.Replace("10596","10597"),legacy.Replace("UDP","TCP"),legacy+"unknown\n"})
    Check(!CaptureSession.KnownLegacyFilter(bad),"legacy recovery rejects changed scope or unknown content");
runner=new(){ListingOverride=legacy};
Check(await CaptureSession.RecoverKnownLegacyFilter(runner) && runner.Calls.Contains("pktmon.exe filter remove"),"verified legacy filter is removed and empty state checked");
runner=new(){ListingOverride=legacy,ActiveLogger=true};
try { await CaptureSession.RecoverKnownLegacyFilter(runner);Check(false,"legacy active trace"); }
catch(IOException) { Check(!runner.Mutated,"legacy recovery preserves an active trace"); }
runner=new(){ListingOverride=legacy,ChangeListingAfter=1};
try { await CaptureSession.RecoverKnownLegacyFilter(runner);Check(false,"legacy concurrent change"); }
catch(IOException) { Check(!runner.Mutated,"legacy recovery rechecks state before any removal"); }
runner=new();runner.Filters.Add("OtherTool");
Check(!await CaptureSession.RecoverKnownLegacyFilter(runner) && !runner.Mutated,"legacy recovery does not remove arbitrary pre-existing filters");
runner=new();session=new(runner,"recording","DriveBench_10596_check_e1234567",runner.Inspect);
try { await session.Start();Check(false,"long filter"); }
catch(ArgumentException) { Check(runner.Calls.Count==0,"long names are rejected before native state is touched"); }
var generated=Enumerable.Range(0,1000).Select(i=>CaptureSession.NewFilterName(i%2==0)).ToArray();
Check(generated.All(n=>n.Length==19) && generated.Distinct().Count()==1000,"both production stages generate short unique names");
runner=new(){TruncateNames=true};
pilot=new(runner,"check",CaptureSession.NewFilterName(true),runner.Inspect);await pilot.Start();await pilot.Finish();
session=new(runner,"recording",CaptureSession.NewFilterName(false),runner.Inspect);await session.Start();await session.Finish();
Check(runner.Filters.Count==0 && pilot.PacketRecords==1 && session.PacketRecords==1,"native name truncation model permits both short-name stages and cleanup");
Console.WriteLine($"{checks} capture orchestration/format checks passed. No Windows native command executed.");

sealed class TempCapture : IDisposable
{
    public string Path { get; } = Directory.CreateTempSubdirectory("drivebench-capture-test-").FullName;
    public void Dispose() { Directory.Delete(Path, true); File.Delete(Path + ".zip"); }
}

sealed class FakeCommands : ICommandRunner
{
    public List<string> Calls=new();public List<string> Filters=new();
    public bool ActiveLogger,UnknownFilterText,ConcurrentFilterOnAdd,Started,Mutated;
    public int StartExit,StopExit,ExportExit,LogmanExit;
    public string? ListingOverride; public int ChangeListingAfter=int.MaxValue; private int listingCount; public bool TruncateNames;
    public string EmptyListing="No filters.";
    public long PacketRecords=1;
    public long Inspect(string path)=>PacketRecords;
    public Task<CommandResult> Run(string exe,params string[] args)
    {
        Calls.Add(exe+" "+string.Join(' ',args));
        CommandResult result;
        if(exe=="logman.exe") result=new(LogmanExit,ActiveLogger?"PktMon Trace Running":"System trace sessions");
        else if(args.Take(2).SequenceEqual(new[]{"filter","list"}))
            result=ListingOverride!=null ? new(0,++listingCount>ChangeListingAfter?"Unknown changed listing":ListingOverride) :new(0,UnknownFilterText?"Unknown listing":Filters.Count==0?EmptyListing:
                "# Name Protocol Port\n"+string.Join('\n',Filters.Select((n,i)=>$" {i+1} {n} UDP 49173")));
        else if(args.Take(2).SequenceEqual(new[]{"filter","add"}))
        { Mutated=true;Filters.Add(TruncateNames && args[2].Length>25 ? args[2][..22]+"..." : args[2]);if(ConcurrentFilterOnAdd) Filters.Add("OtherTool");result=new(0,"Added"); }
        else if(args.Take(2).SequenceEqual(new[]{"filter","remove"})) { Mutated=true;Filters.Clear();ListingOverride=null;result=new(0,"Removed"); }
        else if(args[0]=="start") { Started=StartExit==0;result=new(StartExit,"Start"); }
        else if(args[0]=="stop") { if(StopExit==0) Started=false;result=new(StopExit,"Stop"); }
        else result=new(args[0]=="etl2pcap"?ExportExit:0,"Result");
        return Task.FromResult(result);
    }
}
