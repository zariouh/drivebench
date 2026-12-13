#!/usr/bin/env bash
set -euo pipefail
git worktree add --detach "$RUNNER_TEMP/enrollment-test-source" 00b8982c41fcd6dca5b773c03bafadfce7bc1f19
umask 077
export DRIVEBENCH_PREVIEW_KEYSTORE="$(mktemp "$RUNNER_TEMP/enrollment-key.XXXXXXXX")"
trap 'rm -f "$DRIVEBENCH_PREVIEW_KEYSTORE"' EXIT
printf '%s' "$DRIVEBENCH_PREVIEW_KEYSTORE_B64" | base64 --decode > "$DRIVEBENCH_PREVIEW_KEYSTORE"
unset DRIVEBENCH_PREVIEW_KEYSTORE_B64
cat > "$RUNNER_TEMP/enrollment-test.gradle" <<'GRADLE'
gradle.beforeProject { project ->
    project.pluginManager.withPlugin('com.android.application') {
        project.androidComponents.finalizeDsl { android -> android.testBuildType = "previewRelease" }
    }
}
GRADLE
cd "$RUNNER_TEMP/enrollment-test-source/android"
python - <<'PY'
from pathlib import Path
p = Path('app/src/androidTest/java/com/drivebench/controller/ConnectionLifecycleSmoke.kt')
s = p.read_text()
marker = '        val invitation = PairInfo.parse(pairing)\n'
assert s.count(marker) == 1
s = s.replace(marker, marker + '''        if (args.getString("enrollment_pass") != null) {
            val pass = args.getString("enrollment_pass")
            if (pass == "2") {
                check(PairingVault(targetContext).load().single().pin == invitation.pin)
                runOnMainSync { link.forgetPc(invitation.pin) }
                check(PairingVault(targetContext).load().isEmpty())
            }
            if (pass == "3") check(PairingVault(targetContext).load().single().pin == invitation.pin)
            pairThroughDirectory(cockpit, pairing)
            await("Authenticated automatic operation after QR") {
                link.view.phase == DrivePhase.DRIVING && serviceRunning()
            }
            runOnMainSync { link.disconnectAfterRelease() }
            await("Session and request retired") { !link.connectionActive && !serviceRunning() }
            runOnMainSync { cockpit.finishAndRemoveTask() }
            return
        }
''')
p.write_text(s)
PY
sh ./gradlew --no-daemon -I "$RUNNER_TEMP/enrollment-test.gradle" \
  -PdrivebenchPhase6=true -PdrivebenchUsbCorrection=true -PdrivebenchInputDiagnostics=true \
  -PdrivebenchGyroInput=true -PdrivebenchGravityFeedback=true -PdrivebenchFeedbackPrecision=true \
  -PdrivebenchPostureReacquisition=true -PdrivebenchPhase10=true assemblePreviewReleaseAndroidTest
cp app/build/outputs/apk/androidTest/previewRelease/*.apk "$RUNNER_TEMP/enrollment-instrumentation.apk"
