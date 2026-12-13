"""Extend the pinned test peer's duration and bounded recording capacity.

Only these two typed JVM constants may change. The Android classes, wire
behavior, input workload and Windows pacing code remain byte-identical.
"""
from pathlib import Path
from shutil import copyfile
from struct import unpack_from, pack_into
from zipfile import ZipFile
import sys

source, output = map(Path, sys.argv[1:])

def patch(data, tag_type, fmt, old, new):
    image = bytearray(data)
    assert image[:4] == bytes.fromhex("cafebabe")
    count = unpack_from(">H", image, 8)[0]
    sizes = {3:4, 4:4, 5:8, 6:8, 7:2, 8:2, 9:4, 10:4, 11:4, 12:4, 15:3, 16:2, 17:4, 18:4, 19:2, 20:2}
    i, offset, changes = 1, 10, 0
    constants = []
    while i < count:
        tag = image[offset]
        offset += 1
        if tag == tag_type:
            value = unpack_from(fmt, image, offset)[0]
            constants.append(value)
            # Kotlin may implement an inclusive upper bound with a strict
            # comparison against (maximum + 1).
            if value == old or (tag_type == 5 and value == old + 1):
                pack_into(fmt, image, offset, new + value - old)
                changes += 1
        offset += 2 + unpack_from(">H", image, offset)[0] if tag == 1 else sizes[tag]
        i += 2 if tag in (5, 6) else 1
    assert changes == 1, (old, new, changes, constants)
    return image

for name in ("peer-B.jar", "kotlin-stdlib.jar", "jna-5.17.0.jar"):
    copyfile(source / name, output / name)
with ZipFile(source / "peer-B.jar") as original, ZipFile(output / "sustained.jar", "w") as overlay:
    for name, tag, fmt, old, new in (("Rows", 3, ">i", 65_536, 131_072),
                                      ("PeerKt", 5, ">q", 320_000_000, 950_000_000)):
        path = f"com/drivebench/controller/{name}.class"
        overlay.writestr(path, patch(original.read(path), tag, fmt, old, new))
