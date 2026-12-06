import io
import argparse
import json
import shutil
from pathlib import Path
from zipfile import ZIP_DEFLATED, ZipFile

from PIL import Image, ImageChops, ImageDraw


def pair(left, right, left_label, right_label):
    left, right = [Image.open(path).convert("RGB") for path in (left, right)]
    gap, caption = 12, 34
    out = Image.new("RGB", (left.width + right.width + gap, max(left.height, right.height) + caption), "#242E38")
    draw = ImageDraw.Draw(out)
    draw.text((10, 10), f"{left_label} ({left.width} x {left.height})", fill="white")
    draw.text((left.width + gap + 10, 10), f"{right_label} ({right.width} x {right.height})", fill="white")
    out.paste(left, (0, caption))
    out.paste(right, (left.width + gap, caption))
    return out


def main():
    parser = argparse.ArgumentParser(description="Pair archived browser and full native WPF captures at their original pixel sizes.")
    parser.add_argument("react", type=Path)
    parser.add_argument("wpf", type=Path)
    parser.add_argument("out", type=Path)
    parser.add_argument("--packaged", type=Path)
    args = parser.parse_args()
    args.out.mkdir(parents=True, exist_ok=True)
    common = sorted(set(p.name for p in args.wpf.glob("*.png")) & set(p.name for p in args.react.glob("*.png")))
    if not common:
        parser.error("No corresponding React and WPF images were found.")
    for theme in ("dark", "light"):
        examples = [f"{theme}-{name}.png" for name in ("ready", "usb-ready", "active", "neutral", "pairing", "mismatch", "settings", "saved", "diagnostics")]
        canvas = Image.new("RGB", (1200, 192 * 3), "#242E38")
        draw = ImageDraw.Draw(canvas)
        for index, filename in enumerate(examples):
            if filename not in common:
                continue
            tile = pair(args.react / filename, args.wpf / filename, "Approved React", "Native WPF")
            tile.thumbnail((384, 159))
            x, y = 400 * (index % 3) + 8, 192 * (index // 3)
            draw.text((x, y + 6), filename.removesuffix(".png").replace("-", " "), fill="white")
            canvas.paste(tile, (x, y + 22))
        canvas.save(args.out / f"{theme}-overview.png")
    with ZipFile(args.out / "DriveBench-React-WPF-Comparisons.zip", "w", compression=ZIP_DEFLATED) as archive:
        archive.write(args.react / "geometry.json", "react/geometry.json")
        archive.write(args.wpf / "native-geometry.json", "native/native-geometry.json")
        archive.write(args.wpf / "SOURCE_COMMIT.txt", "native/SOURCE_COMMIT.txt")
        for filename in common:
            reference = args.react / filename
            archive.write(reference, f"react/{filename}")
            if "-dialog-" in filename:
                # Compare the actual dialog rectangles. The full browser capture is also retained.
                reference = reference.with_name(f"{reference.stem}-crop.png")
                archive.write(reference, f"react/{reference.name}")
            native = args.wpf / filename
            comparison = pair(reference, native, "Approved React", "Native WPF")
            png = io.BytesIO()
            comparison.save(png, format="PNG")
            archive.writestr(f"paired/{filename}", png.getbuffer())
        for path in sorted(args.wpf.glob("*.png")):
            archive.write(path, f"native/{path.name}")
        for stem in ("dark-ready", "dark-active", "light-ready", "light-active"):
            ref = Image.open(args.react / f"{stem}.png").convert("RGB")
            native = Image.open(args.wpf / f"{stem}.png").convert("RGB")
            if ref.size == native.size:
                diff = ImageChops.difference(ref, native)
                path = args.out / f"{stem}-difference.png"
                diff.save(path)
                archive.write(path, f"difference/{path.name}")
                path.unlink()
        if args.packaged:
            before = args.packaged / "00-published-0.3.45.png"
            after = args.packaged / "01-packaged-redesign.png"
            if before.exists() and after.exists():
                output = args.out / "DriveBench-Receiver-Before-and-After.png"
                pair(before, after, "Receiver 0.3.45", "Receiver 0.3.46").save(output)
                archive.write(output, output.name)
    ref = json.loads((args.react / "geometry.json").read_text())["dark-ready"]
    wpf = json.loads((args.wpf / "native-geometry.json").read_text())["dark-ready"]
    lines = ["Reference desktop bounds in DIPs. Coordinate order is left, top, width, height.", ""]
    for css, name in [(".caption", "Caption"), (".sidebar", "Rail"), (".workspace", "Workspace"),
                      (".transport-grid", "TransportPicker"), (".transport-choice", "LocalChoice")]:
        if name in wpf:
            lines.append(f"{name}: React {ref[css][:4]} / WPF {wpf[name]}")
    lines.append(f"Corresponding states and dialogs: {len(common)}.")
    (args.out / "bounds.txt").write_text("\n".join(lines) + "\n")
    shutil.copyfile(args.wpf / "SOURCE_COMMIT.txt", args.out / "SOURCE_COMMIT.txt")


if __name__ == "__main__":
    main()
