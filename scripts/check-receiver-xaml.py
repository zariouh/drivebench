"""Check Receiver shell, theme references and scroll-free screen markup."""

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
    expected_mode = "CanMinimize" if path == "MainWindow.xaml" else "NoResize"
    if screen:
        if tree.get("ResizeMode") != expected_mode:
            mistakes.append("unexpected ResizeMode")
        if tree.get("AllowsTransparency") == "True" or tree.get("WindowStyle") == "None":
            mistakes.append("native caption behavior requires WindowChrome")
        if sum(short(node.tag) == "ReceiverCaption" for node in tree.iter()) != 1:
            mistakes.append("expected exactly one ReceiverCaption")
        if sum(short(node.tag) == "WindowChrome" for node in tree.iter()) != 1:
            mistakes.append("expected exactly one WindowChrome")

    for node in tree.iter():
        tag = short(node.tag)
        if tag in {"ScrollViewer", "ScrollBar", "VirtualizingStackPanel", "FlowDocumentScrollViewer"}:
            mistakes.append(f"{tag} introduces an application-owned scrolling surface")
        if screen and tag in {"Style", "ControlTemplate", "ResourceDictionary"}:
            mistakes.append(f"{tag} belongs in the shared dictionaries")
        if screen and tag == "ComboBox" and node.get(XAML + "Name") != "ThemePicker":
            mistakes.append("only the three bounded Appearance choices use a popup")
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
                if not (node.get(XAML + "Name") == "QrFrame" and prop == "Background" and value == "White"):
                    mistakes.append(f"{tag}.{prop} must refer to a shared brush")
    return mistakes


class CheckerTests(unittest.TestCase):
    def test_accepts_shared_resources_and_a_single_caption(self):
        root = ET.fromstring('<Window ResizeMode="CanMinimize" FontSize="{DynamicResource BodySize}"><WindowChrome/><ReceiverCaption/></Window>')
        self.assertEqual(inspect("MainWindow.xaml", root, {"BodySize"}), [])

    def test_rejects_local_styling_scrolling_and_native_maximize(self):
        root = ET.fromstring('<Window ResizeMode="CanResize"><ScrollViewer><TextBlock Foreground="#FFF" FontSize="12" /></ScrollViewer><ReceiverCaption/><ReceiverCaption/></Window>')
        errors = inspect("MainWindow.xaml", root, set())
        for expected in ("ResizeMode", "ScrollViewer", "local color", "typography", "ReceiverCaption", "WindowChrome"):
            self.assertTrue(any(expected in issue for issue in errors), expected)

    def test_finds_missing_keys_unbounded_choices_and_duplicate_templates(self):
        root = ET.fromstring('<Window ResizeMode="CanMinimize"><WindowChrome/><ReceiverCaption/><ComboBox/><ControlTemplate/><Button Style="{StaticResource Missing}"/></Window>')
        errors = inspect("MainWindow.xaml", root, set())
        self.assertEqual(len(errors), 3)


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
    keys.update(re.findall(r'resources\["([A-Za-z]+Size)"\]', appearance))
    for path, tree in files.items():
        issues.extend(f"{path}: {issue}" for issue in inspect(path, tree, keys))
    if issues:
        print("\n".join(issues), file=sys.stderr)
        return 1
    print(f"PASS: shared design resources and scroll-free shell checked in {len(files)} XAML files.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
