#!/usr/bin/env bash
# Run before signing, without loading signing credentials.
set -euo pipefail
source verification/preview-options.sh
cd android
sh ./gradlew --no-daemon "${flags[@]}" -PdigitalTouchFixture=true testPreviewReleaseUnitTest \
  --tests '*GyroGeometryTest' --tests '*GyroSubscriptionTest' --tests '*GyroCalibrationTest.rateResponse*' \
  --tests '*PostureReacquisitionTest' --tests '*InputPublicationTest' --tests '*DigitalInputTest' \
  --tests '*CompactInputDiagnosticsTest' --tests '*UdpPacingTest' --tests '*LanWireTest' --tests '*DigitalTouchDispatchTest' \
  --tests '*DrivingProfileTest.firstNewPage*' --tests '*DrivingProfileTest.modalNeutral*' \
  --tests '*DrivingProfileTest.surfaceLoss*'
python3 - <<'PY'
from pathlib import Path
import xml.etree.ElementTree as ET
suites = {}
for path in Path('app/build/test-results/testPreviewReleaseUnitTest').glob('TEST-*.xml'):
    suite = ET.parse(path).getroot()
    if any(int(suite.get(key)) for key in ('skipped', 'errors', 'failures')):
        raise SystemExit(f'Incomplete release regressions in {path}')
    suites[suite.get('name').split('.')[-1]] = int(suite.get('tests'))
for name in ('GyroGeometry', 'GyroSubscription', 'GyroCalibration', 'PostureReacquisition', 'InputPublication',
             'DigitalInput', 'CompactInputDiagnostics', 'UdpPacing', 'LanWire', 'DigitalTouchDispatch', 'DrivingProfile'):
    if suites.get(name + 'Test', 0) < (3 if name == 'DrivingProfile' else 1):
        raise SystemExit(f'Missing {name} coverage')
print(f'::notice::Verified {sum(suites.values())} previewRelease input checks')
PY
