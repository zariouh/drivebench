"""Check the actual unminified previewRelease DEX using Android SDK dexdump."""
import json
import re
import subprocess
import sys
import zipfile


def check(dexdump, apk, revision, version, code):
    expected = dict(APPLICATION_ID="com.drivebench.controller.preview", BUILD_TYPE="previewRelease",
                    DEBUG=False, ART_ENGINEERING=False, HUD_RECORDER=False, FLIGHT_RECORDER=False,
                    MINIMAL_DIAGNOSTICS=True, WIFI_LOW_LATENCY=True, SOURCE_REVISION=revision,
                    VERSION_CODE=int(code), VERSION_NAME=version)
    if not re.fullmatch("[a-f0-9]{40}", revision):
        raise ValueError("Missing production revision")
    classes = set()
    actual = {}
    current = field = None
    with subprocess.Popen([dexdump, apk], stdout=subprocess.PIPE, text=True, errors="replace") as proc:
        for line in proc.stdout:
            if "Class descriptor  :" in line:
                current = line.split(":", 1)[1].strip(" '\n")
                classes.add(current)
                field = None
            elif current == "Lcom/drivebench/controller/BuildConfig;":
                key, _, value = line.partition(":")
                if key.strip() == "name":
                    field = value.strip(" '\n")
                elif key.strip() == "value" and field in expected:
                    actual[field] = json.loads(value)
        if proc.wait():
            raise ValueError("Cannot inspect DEX")
    if actual != expected:
        raise ValueError(f"Unexpected preview DEX fields {actual}, expected {expected}")
    for name in ("MainActivity", "PhoneLink", "GyroSteering", "CompactInputDiagnostics", "CompactAndroidTrace"):
        if f"Lcom/drivebench/controller/{name};" not in classes:
            raise ValueError(f"Missing {name}")
    if any(c.endswith(("/ArtLabActivity;", "/ArtRuntimeTrial;")) for c in classes):
        raise ValueError("Engineering class in preview APK")
    with zipfile.ZipFile(apk) as package:
        profiles = [p for p in package.namelist() if p.startswith("assets/dexopt/")]
        print("Verified preview DEX", actual, "packaged profile assets", profiles)


if __name__ == "__main__":
    check(*sys.argv[1:])
