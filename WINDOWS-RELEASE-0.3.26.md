# DriveBench Windows Receiver 0.3.26

Receiver 0.3.26 uses the Windows-qualified first-eviction optimization. The bridge replaces the LINQ minimum call with a direct dictionary scan and still evicts the smallest unsigned key. The 128-entry map, acknowledgement rules, OSR mitigation, pairing, existing opt-in admission recorder, source expiry and output supervision follow the tested Receiver baseline. Output Host remains 0.3.20.

The native Windows comparison covered three paired untraced runs and three paired CLR-traced runs. The untraced median at armed frame 129 moved from 8.506 ms to 2.417 ms. The traced median moved from 9.374 ms to 3.062 ms. Every run reached neutral on Stop. No candidate frame in the tested 120–150 window reached 5 ms. A smaller first-use cost remains.

| Build input | Identity |
|---|---|
| Windows-qualified Transport commit | `02830c5741503f49e692a35a5bb507bc504cf6fb` |
| Admission-worker OSR mitigation | `ab27fa5a87a5d90e5a506595b7b5e0bb3618722c` |
| Packaged Transport SHA-256 | `fe7a41eb72449dd1a5faf7d132894e345b16901bee8d3850a640b7807d1737b0` |
| Packaged Core SHA-256 | `94a40d1a7f88be903f8a1de974bc81166a9ac101c361c8d06e3123fb8393f34d` |
| Native qualification archive SHA-256 | `5ebf75a408794e663df1c390e7b6d65385aa6799a72a851f7b4a9e08d8beb868` |

The release rebuilt the Receiver assembly and WPF resources from this source. The Windows x64 package carries the exact qualified Transport and Core bytes, plus the existing self-contained .NET 10.0.14 runtime, apphost wrappers and Output Host. The Receiver identifies itself as 0.3.26 in the window and in managed assembly metadata. Explorer can still show the reused launcher's older file version.

The Windows qualification ran the Receiver bridge against a loopback mock Host. Packaged Transport/Core passed the focused mapping, lifecycle, and production OutputLoop tests over TCP. The full Linux network suite still encounters the held-throttle assertion previously reproduced on the baseline. Windows WPF startup, native Host IPC and ViGEm are outside this qualification.
