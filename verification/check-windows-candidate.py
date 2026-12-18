"""Verify the final portable ZIP after Receiver-only Crossgen2 substitution."""
import runpy
import sys

package = runpy.run_path("scripts/check-startup-packages.py")


def check(info, revision):
    if info["source"] != revision:
        raise ValueError("Wrong package source")
    files = set(info["inventory"])
    required = {"DriveBench.exe", "app/coreclr.dll", "app/hostfxr.dll", "app/hostpolicy.dll",
                "app/Nefarius.ViGEm.Client.dll", "app/DriveBench.Host.exe", "app/DriveBench.Receiver.exe",
                "app/DriveBench.Capture.exe", "app/DriveBench.Transport.dll", "app/DriveBench.Core.dll"}
    if required - files:
        raise ValueError(f"Missing files {required - files}")
    if any(f.lower().endswith((".zip", "ucrtbased.dll", "vcruntime140d.dll")) for f in files):
        raise ValueError("Nested ZIP or debug runtime")
    # Same accepted x64 runtime binary as the portable launch check.
    if info["inventory"]["app/coreclr.dll"] != "1bc65b8d45474b19adf3ca85ce881087aff599ffc72b2c1a323e878227757b65":
        raise ValueError("Bundled CoreCLR binary mismatch")
    images = {f for f in info["r2r"] if f.startswith("app/DriveBench.")}
    if images != {package["RECEIVER"]}:
        raise ValueError(f"Wrong DriveBench ReadyToRun images {images}")
    tier = "System.Runtime.TieredCompilation"
    for name in ("Receiver", "Host", "Capture"):
        cfg = info["runtime"][name]
        frameworks = {f["name"]: f["version"] for f in cfg["includedFrameworks"]}
        if frameworks.get("Microsoft.NETCore.App") != "10.0.14" or (
            name == "Receiver" and frameworks.get("Microsoft.WindowsDesktop.App") != "10.0.14"
        ):
            raise ValueError(f"Wrong bundled runtime for {name}: {frameworks}")
        props = cfg.get("configProperties", {})
        if name == "Receiver" and props.get(tier) is not False:
            raise ValueError("Receiver tiering must be disabled")
        if name == "Host" and (props.get(tier) is not True or props.get(tier + ".QuickJitForLoops") is not False):
            raise ValueError("Wrong Host tiering or loop policy")
        print(name, frameworks, props)
    print("Verified", revision, len(files), "file digests and ReadyToRun isolation")


if __name__ == "__main__":
    if not __debug__:
        raise RuntimeError("Package inventory checks need Python assertions enabled")
    check(package["inspect"](sys.argv[1]), sys.argv[2])
