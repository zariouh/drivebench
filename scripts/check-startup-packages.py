#!/usr/bin/env python3
"""Inspect portable packages and verify Receiver-only ReadyToRun isolation."""
import argparse
import hashlib
import json
import struct
from zipfile import ZipFile


RECEIVER = "app/DriveBench.Receiver.dll"
CHECKSUMS = "docs/SHA256SUMS.txt"


def ready_to_run(image):
    def read(fmt, offset):
        return struct.unpack_from("<" + fmt, image, offset)

    if not image.startswith(b"MZ"):
        return False
    pe, = read("I", 60)
    assert image[pe:pe + 4] == b"PE\0\0"
    section_count, = read("H", pe + 6)
    optional_size, = read("H", pe + 20)
    optional = pe + 24
    magic, = read("H", optional)
    directory_count_offset = optional + (108 if magic == 0x20B else 92)
    directory_count, = read("I", directory_count_offset)
    if directory_count <= 14:
        return False
    clr_rva, clr_size = read("II", directory_count_offset + 4 + 14 * 8)
    if not clr_rva or clr_size < 72:
        return False

    def file_offset(rva):
        for index in range(section_count):
            section = optional + optional_size + index * 40
            _, address, size, raw = read("IIII", section + 8)
            if address <= rva < address + size:
                return raw + rva - address
        raise ValueError(f"Invalid PE section RVA {rva:#x}")

    native_rva, native_size = read("II", file_offset(clr_rva) + 64)
    if not native_rva or native_size < 4:
        return False
    signature, = read("I", file_offset(native_rva))
    return signature == 0x00525452


def inspect(path):
    with ZipFile(path) as bundle:
        manifest = bundle.read(CHECKSUMS).decode("utf-8-sig").splitlines()
        inventory = dict(line.split("  ", 1)[::-1] for line in manifest)
        assert len(bundle.namelist()) == len(inventory) + 1
        assert set(bundle.namelist()) == set(inventory) | {CHECKSUMS}
        r2r = set()
        for name, expected in inventory.items():
            data = bundle.read(name)
            assert hashlib.sha256(data).hexdigest() == expected, name
            if name.endswith((".dll", ".exe")) and ready_to_run(data):
                r2r.add(name)
        source = bundle.read("docs/SOURCE_COMMIT.txt").decode().strip()
        return {
            "inventory": inventory, "source": source, "r2r": r2r,
            "receiverBytes": bundle.getinfo(RECEIVER).file_size,
            "size": bundle.fp.seek(0, 2),
            "runtime": {
                name: json.loads(bundle.read(f"app/DriveBench.{name}.runtimeconfig.json"))["runtimeOptions"]
                for name in ("Receiver", "Host", "Capture")
            },
            "versions": json.loads(bundle.read("app/DriveBench.Receiver.deps.json"))["libraries"],
        }


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("conventional")
    parser.add_argument("--baseline")
    parser.add_argument("--experiment")
    parser.add_argument("--source")
    parser.add_argument("--receiver-version", default="0.3.52-preview")
    parser.add_argument("--transport-version", default="0.3.23")
    parser.add_argument("--core-version", default="0.3.15")
    parser.add_argument("--host-policy-b", action="store_true")
    args = parser.parse_args()

    normal = inspect(args.conventional)
    print(f"Conventional ZIP {normal['size']} bytes, {len(normal['inventory'])} file digests, source {normal['source']}")
    print(f"Existing ReadyToRun images: {len(normal['r2r'])} (including the bundled WPF and framework assemblies)")
    assert RECEIVER not in normal["r2r"]
    assert normal["runtime"]["Receiver"]["configProperties"]["System.Runtime.TieredCompilation"] is False
    host_policy = {
        "System.Runtime.TieredCompilation": True,
        "System.Runtime.TieredCompilation.QuickJitForLoops": False,
    } if args.host_policy_b else {}
    host_config = normal["runtime"]["Host"]["configProperties"]
    for knob in ("System.Runtime.TieredCompilation", "System.Runtime.TieredCompilation.QuickJitForLoops"):
        assert host_config.get(knob) is host_policy.get(knob), knob
    if args.source:
        assert normal["source"] == args.source
        for component, version in (
            ("Receiver", args.receiver_version), ("Transport", args.transport_version), ("Core", args.core_version)
        ):
            assert f"DriveBench.{component}/{version}" in normal["versions"]
    if args.baseline:
        baseline = inspect(args.baseline)
        expect = baseline["r2r"] - {RECEIVER}
        assert normal["r2r"] == expect
        baseline["runtime"]["Host"]["configProperties"].update(host_policy)
        assert normal["runtime"] == baseline["runtime"]
        for name in baseline["inventory"].keys() & normal["inventory"].keys():
            if name.startswith("app/") and not name.rsplit("/", 1)[-1].startswith("DriveBench."):
                assert normal["inventory"][name] == baseline["inventory"][name], name
        print("Bundled framework ReadyToRun inventory, shared runtime and third-party hashes match the baseline.")
    if args.experiment:
        experiment = inspect(args.experiment)
        assert experiment["source"] == normal["source"]
        assert experiment["r2r"] == normal["r2r"] | {RECEIVER}
        assert experiment["inventory"].keys() == normal["inventory"].keys()
        changed = {name for name in normal["inventory"] if normal["inventory"][name] != experiment["inventory"][name]}
        assert changed == {RECEIVER}, changed
        print(f"ReadyToRun ZIP {experiment['size']} bytes, delta {experiment['size'] - normal['size']:+} bytes")
        print(f"Receiver DLL {normal['receiverBytes']} to {experiment['receiverBytes']} bytes")
        print("Only app/DriveBench.Receiver.dll differs apart from the regenerated checksum manifest.")


if __name__ == "__main__":
    main()
