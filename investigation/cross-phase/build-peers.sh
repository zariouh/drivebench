#!/usr/bin/env bash
set -euo pipefail
lab=$(cd "$(dirname "$0")" && pwd)
output=$1
temp=$2
mkdir -p "$output"
baseline=c727f6990268b582ea32c82df1389734d740f457
git -C "$lab" worktree add --detach "$temp/replay-a" "$baseline"
for variant in A B; do
  if [[ "$variant" == A ]]; then
    root="$temp/replay-a"
    revision="$baseline"
    extra=()
  else
    root=$(git -C "$lab" rev-parse --show-toplevel)
    revision=bf75070adcb3b4b75dcfb841c482cf5bf6d0d523
    git -C "$root" diff --exit-code "$revision" -- android
    extra=(-PdrivebenchPhase10=true)
  fi
  cd "$root/android"
  testsrc=app/src/test/java/com/drivebench/controller
  cp "$lab/Peer.kt" "$testsrc/Peer.kt"
  cp "$lab/Adapter$variant.kt" "$testsrc/ReplayAdapter.kt"
  GITHUB_SHA="$revision" sh ./gradlew --no-daemon -PdrivebenchPhase6=true -PdrivebenchUsbCorrection=true -PdrivebenchInputDiagnostics=true -PdrivebenchGyroInput=true -PdrivebenchGravityFeedback=true -PdrivebenchFeedbackPrecision=true -PdrivebenchPostureReacquisition=true "${extra[@]}" :app:compilePreviewReleaseUnitTestKotlin
  jar cf "$output/peer-$variant.jar" -C app/build/tmp/kotlin-classes/previewRelease . -C app/build/tmp/kotlin-classes/previewReleaseUnitTest com/drivebench/controller -C app/build/intermediates/javac/previewRelease/compilePreviewReleaseJavaWithJavac/classes .
done
stdlib=$(find "${GRADLE_USER_HOME:-$HOME/.gradle}"/caches/modules-2/files-2.1/org.jetbrains.kotlin/kotlin-stdlib/2.1.20 -name kotlin-stdlib-2.1.20.jar -print -quit)
cp "$stdlib" "$output/kotlin-stdlib.jar"
