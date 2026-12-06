import argparse
import hashlib
import json
from pathlib import Path
from zipfile import ZipFile


def digest(data):
    return hashlib.sha256(data).hexdigest()


def read_digests(manifest):
    result = {}
    for line in manifest.splitlines():
        checksum, relative_path = line.split(maxsplit=1)
        if relative_path in result:
            raise ValueError(f"Duplicate entry in manifest: {relative_path}")
        result[relative_path] = checksum.lower()
    return result


def main():
    parser = argparse.ArgumentParser(description="Verify the downloaded portable build and native screenshot ZIP.")
    parser.add_argument("downloads", type=Path)
    parser.add_argument("source")
    parser.add_argument("captures", type=Path, help="Exact-source native evidence directory")
    args = parser.parse_args()
    package = "DriveBench-Windows-Receiver-0.3.46-Host-0.3.33-x64.zip"
    gallery = "DriveBench-Receiver-WPF-Screenshots.zip"
    root = args.downloads
    assert (root / "WINDOWS_SOURCE_COMMIT.txt").read_text().strip() == args.source
    outer = read_digests((root / "SHA256SUMS.txt").read_text())
    assert set(outer) == {package, gallery}
    for name, checksum in outer.items():
        assert digest((root / name).read_bytes()) == checksum, name

    with ZipFile(root / package) as archive:
        entries = archive.namelist()
        assert len(entries) == len(set(entries))
        assert archive.read("docs/SOURCE_COMMIT.txt").decode().strip() == args.source
        assert set(name.partition("/")[0] for name in entries) == {"DriveBench.exe", "README.txt", "app", "docs", "licenses", "tools"}
        manifest = read_digests(archive.read("docs/SHA256SUMS.txt").decode("utf-8-sig"))
        assert manifest.keys() | {"docs/SHA256SUMS.txt"} == set(entries)
        for name, checksum in manifest.items():
            assert digest(archive.read(name)) == checksum, name
        for role, version, tiering in (("Receiver", "0.3.46", False), ("Host", "0.3.33", None)):
            stem = f"DriveBench.{role}"
            deps = json.loads(archive.read(f"app/{stem}.deps.json"))
            own_version = next(entry.partition("/")[2] for entry in deps["libraries"] if entry.startswith(stem + "/"))
            assert own_version.split("-")[0] == version, own_version
            cfg = json.loads(archive.read(f"app/{stem}.runtimeconfig.json"))["runtimeOptions"]
            assert cfg["configProperties"].get("System.Runtime.TieredCompilation") is tiering
            assert cfg["includedFrameworks"] and all(f["version"] == "10.0.14" for f in cfg["includedFrameworks"])
        assert any("Run-DriveBench-Application-Trace" in name for name in entries)
        assert "licenses/OFL.txt" in entries, "Inter license missing"
        assert any("Lucide-LICENSE" in name for name in entries), "Lucide license missing"
        print(f"Portable ZIP: {len(entries)} entries, {len(manifest)} internal digests, .NET 10.0.14, Receiver 0.3.46 and Host 0.3.33.")

    assert (args.captures / "SOURCE_COMMIT.txt").read_text().strip() == args.source
    with ZipFile(root / gallery) as archive:
        present = {name.removeprefix("./"): name for name in archive.namelist()}
        pngs = list(args.captures.glob("*.png"))
        assert len(present) == len(pngs) + 1
        for path in pngs:
            assert archive.read(present[path.name]) == path.read_bytes(), path.name
        geometry = "native-geometry.json"
        # The Git checkout of the evidence branch normalizes Windows CRLF to LF.
        assert archive.read(present[geometry]).replace(b"\r\n", b"\n") == (args.captures / geometry).read_bytes().replace(b"\r\n", b"\n")
        print(f"Native gallery: {len(pngs)} exact-source PNGs match byte for byte. Geometry matches after line-ending normalization.")

    print(f"Source: {args.source}")
    for name, checksum in outer.items():
        print(f"{checksum}  {name}")


if __name__ == "__main__":
    main()
