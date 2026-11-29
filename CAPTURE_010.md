# DriveBench network capture companion0.1.0

Keep **Receiver0.3.5 and Android0.3.4**. This companion observes existing traffic to locate the remaining pause. It creates no controller, opens no network socket, sends no heartbeat/input/probe and changes no application timeout, firewall or Wi-Fi setting.

## Run one capture

1. Extract all files from `drivebench-network-capture-0.1.0.zip` into your **existing Receiver0.3.5 folder**, beside DriveBench.Receiver.exe. The companion reuses that folder's runtime; it is not a standalone runtime bundle. It adds new files and does not replace the receiver/Host.
2. Start/pair the receiver and phone normally. Open **DriveBench.Capture.exe**. Approve Windows' administrator prompt; Windows requires elevation for network-interface packet capture.
3. Press Enter in the capture window, then drive normally. After the first phone pause, return to that window and press Enter. If Resume stays at WAITING, record that state for about20seconds and press Enter instead. No repeated pairing/driver diagnostic is required.
4. The companion stops capture, exports it and prints the path to a **DriveBench-capture-…zip on your Desktop**. Attach that generated ZIP in chat. Keep the capture window open until it reports completion. It automatically stops recording after five minutes if you do not press Enter.

If capture cannot start, it generates a ZIP of the command/error report where possible. Send that result. It deliberately leaves existing Packet Monitor sessions and filters untouched; unsupported/unrecognized filter output is a stop condition, not permission to clear global settings. A failed stop is shown prominently; it is never reported as a completed capture.

## What is recorded

Windows Packet Monitor records existing **UDP port49173** at NIC capture points, both input and feedback directions. The first256bytes per packet are requested, enough for the implemented88/80byte payloads and ordinary network headers. The ETL is circular and bounded to16MB; the requested run is at most five minutes. Export/statistics happen after stopping. Pairing/control TLS port49174 is excluded by the filter.

The result includes raw ETL, PCAPNG where export succeeds, native counters/buffer statistics, a command log and completion information. Local IP/MAC addresses, packet/session/epoch numbers, timing, control values and authentication tags can appear. Session authentication keys and pairing credentials are not written by this companion. The output stays on your PC until you attach it.

Preflight refuses an already active PktMon logger or existing/unknown filters. The tool adds one uniquely named filter only after seeing an empty filter list. Cleanup uses `filter remove` only while its own filter is still the sole listed filter, because that Windows command removes all filters. If another tool adds a filter meanwhile, cleanup leaves the listing intact and records a note. It never unloads a driver or resets the firewall.

## What the capture can establish

- A corresponding input gap at a Windows NIC capture point places the interruption at or before that observation boundary. That does not isolate the phone radio, access point/hotspot, PC NIC/driver queues or capture loss individually.
- Timely incoming input at that boundary while application-processed input stalls points toward later PC receive/processing work and needs application-state correlation.
- Timely outgoing feedback at that boundary followed by phone feedback timeout points toward delivery/phone reception after the capture point, subject to event correlation and capture-loss checks.

PktMon timestamps are not over-air timestamps. Virtual and physical NICs can expose duplicate appearances; analysis must retain interface identity and correlate packet sequences rather than count duplicates as loss. Preserve ETL/statistics because PCAPNG omits some drop/flow metadata. The current phone logs alone cannot make these distinctions.

## Verification boundary

**16 compiled orchestration checks pass** using a fake native-command runner. Tests cover ownership, bounded/port-specific commands, existing-capture/filter refusal, unrecognized output, failed start/stop/export, concurrent filter changes and conservative cleanup. The Windows x64 self-contained publish succeeds. Package verification checks runtime compatibility with the existing Receiver0.3.5 package, executable manifest, CRC and hashes.

**No Windows native Packet Monitor command was executed in the build environment.** The first run on the user's PC remains pending. The companion is an evidence tool, not a delivered pause fix. Receiver/Android/Host application source and binaries are unchanged; their earlier67network/21core/49Android results remain historical evidence and were not rerun for this tool.

## Developer build

Build the linked pure orchestration tests with `dotnet run --project tests/DriveBench.CaptureTests -c Release`. Publish the companion with `dotnet publish src/DriveBench.Capture -c Release -r win-x64 --self-contained true`. Only its uniquely named application files are added to the verified existing runtime; never copy a console WindowsBase.dll facade over the WPF implementation.

Microsoft references checked1November2026:

- https://learn.microsoft.com/en-us/windows-server/networking/technologies/pktmon/pktmon-syntax
- https://learn.microsoft.com/en-us/windows-server/administration/windows-commands/pktmon-start
- https://learn.microsoft.com/en-us/windows-server/administration/windows-commands/pktmon-filter
- https://learn.microsoft.com/en-us/windows-server/administration/windows-commands/pktmon-filter-add
- https://learn.microsoft.com/en-us/windows-server/administration/windows-commands/pktmon-etl2pcap
