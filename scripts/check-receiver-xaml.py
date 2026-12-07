"""Check Receiver shell, theme references and reference shell and bounded scrolling."""

import re
import sys
import unittest
import xml.etree.ElementTree as ET
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1] / "src" / "DriveBench.Receiver"
XAML = "{http://schemas.microsoft.com/winfx/2006/xaml}"
RESOURCES = re.compile(r"\{(?:Static|Dynamic)Resource\s+([\w.]+)\}")
COLORS = re.compile(r"#[\da-fA-F]{3,8}\Z")
TEXT_PROPERTIES = {"FontFamily", "FontSize", "FontWeight", "LineHeight"}


def short(tag):
    return tag.split("}")[-1]


def inspect(path, tree, keys):
    mistakes = []
    screen = path in {"MainWindow.xaml", "ReceiverConfirmation.xaml"}
    if path == "MainWindow.xaml":
        if (tree.get("Width"), tree.get("Height"), tree.get("ResizeMode")) != ("1280", "820", "CanMinimize"):
            mistakes.append("expected a non-maximizable 1280 by 820 reference window")
        if tree.get("AllowsTransparency") == "True" or tree.get("WindowStyle") == "None":
            mistakes.append("the main caption requires native WindowChrome")
        if sum(short(node.tag) == "ReceiverCaption" for node in tree.iter()) != 1:
            mistakes.append("expected exactly one ReceiverCaption")
        if sum(short(node.tag) == "WindowChrome" for node in tree.iter()) != 1:
            mistakes.append("expected exactly one WindowChrome")
    scroll_count = sum(short(node.tag) == "ScrollViewer" for node in tree.iter())
    if screen and scroll_count != 1:
        mistakes.append("expected one bounded workspace or dialog scroll surface")

    for node in tree.iter():
        tag = short(node.tag)
        if tag == "ScrollViewer" and node.get("HorizontalScrollBarVisibility") != "Disabled":
            mistakes.append("workspace and dialog content must reflow horizontally")
        if screen and tag == "ControlTemplate":
            mistakes.append("control templates belong in the shared dictionaries")
        for attribute, value in node.attrib.items():
            prop = short(attribute)
            for ref in RESOURCES.finditer(value):
                if ref[1] not in keys:
                    mistakes.append(f"{tag}.{prop} references missing resource {ref[1]}")
            if screen and prop in TEXT_PROPERTIES and not RESOURCES.fullmatch(value):
                mistakes.append(f"{tag}.{prop} overrides shared typography")
            if screen and COLORS.fullmatch(value):
                mistakes.append(f"{tag}.{prop} declares a local color")
            if screen and prop in {"Background", "Foreground", "Stroke", "Fill", "BorderBrush"} and not value.startswith("{"):
                if not (node.get(XAML + "Name") == "QrFrame" and prop == "Background" and value == "White") and not (path == "ReceiverConfirmation.xaml" and tag == "Window" and value == "Transparent"):
                    mistakes.append(f"{tag}.{prop} must refer to a shared brush")
    return mistakes


class CheckerTests(unittest.TestCase):
    def test_accepts_reference_shell(self):
        root = ET.fromstring('<Window Width="1280" Height="820" ResizeMode="CanMinimize" FontSize="{DynamicResource BodySize}"><WindowChrome/><ReceiverCaption/><ScrollViewer HorizontalScrollBarVisibility="Disabled"/></Window>')
        self.assertEqual(inspect("MainWindow.xaml", root, {"BodySize"}), [])

    def test_rejects_wrong_shell_and_literal_styles(self):
        root = ET.fromstring('<Window Width="528" Height="428" ResizeMode="CanMinimize"><ScrollViewer/><TextBlock Foreground="#FFF" FontSize="12"/><ReceiverCaption/><ReceiverCaption/></Window>')
        errors = inspect("MainWindow.xaml", root, set())
        for expected in ("non-maximizable", "horizontally", "local color", "typography", "ReceiverCaption", "WindowChrome"):
            self.assertTrue(any(expected in issue for issue in errors), expected)

    def test_finds_missing_resources_and_nested_scroll_surfaces(self):
        root = ET.fromstring('<Window Width="1280" Height="820" ResizeMode="CanMinimize"><WindowChrome/><ReceiverCaption/><ScrollViewer HorizontalScrollBarVisibility="Disabled"><ScrollViewer HorizontalScrollBarVisibility="Disabled"/></ScrollViewer><Button Style="{StaticResource Missing}"/></Window>')
        self.assertEqual(len(inspect("MainWindow.xaml", root, set())), 2)


def main():
    tests = unittest.defaultTestLoader.loadTestsFromTestCase(CheckerTests)
    if not unittest.TextTestRunner(verbosity=1).run(tests).wasSuccessful():
        return 1
    files = {path.name: ET.parse(path).getroot() for path in sorted(ROOT.rglob("*.xaml"))}
    keys = set()
    issues = []
    for name, tree in files.items():
        for node in tree.iter():
            key = node.get(XAML + "Key")
            if key in keys:
                issues.append(f"{name}: duplicate shared key {key}")
            if key:
                keys.add(key)
    # Palette and text sizes are registered dynamically by ReceiverAppearance.
    appearance = (ROOT / "ReceiverAppearance.cs").read_text()
    keys.update(match + "Brush" for match in re.findall(r'\("([A-Za-z]+)", "#[a-fA-F\d]+"', appearance))
    keys.update(re.findall(r'\("([A-Za-z]+(?:Size|Line))", [0-9.]+\)', appearance))
    for path, tree in files.items():
        issues.extend(f"{path}: {issue}" for issue in inspect(path, tree, keys))
    if issues:
        print("\n".join(issues), file=sys.stderr)
        return 1
    print(f"PASS: shared reference resources and native shell checked in {len(files)} XAML files.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
