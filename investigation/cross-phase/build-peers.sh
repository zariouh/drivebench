#!/usr/bin/env bash
set -euo pipefail
lab=$(cd "$(dirname "$0")" && pwd)
output=$1
temp=$2
mkdir -p "$output"
baseline=c727f6990268b582ea32c82df1389734d740f457
git -C "$lab" worktree add --detach "$temp/replay-a" "$baseline"
cache="${GRADLE_USER_HOME:-$HOME/.gradle}/caches/modules-2/files-2.1"
jarpath() { find "$cache/$1/$2/$3" -name "$2-$3.jar" -print -quit; }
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
  GITHUB_SHA="$revision" sh ./gradlew --no-daemon -PdrivebenchPhase6=true -PdrivebenchUsbCorrection=true -PdrivebenchInputDiagnostics=true -PdrivebenchGyroInput=true -PdrivebenchGravityFeedback=true -PdrivebenchFeedbackPrecision=true -PdrivebenchPostureReacquisition=true "${extra[@]}" :app:compilePreviewReleaseJavaWithJavac
  classes="$PWD/app/build/tmp/kotlin-classes/previewRelease"
  config="$PWD/app/build/intermediates/javac/previewRelease/compilePreviewReleaseJavaWithJavac/classes"
  replay="$temp/peer-$variant"
  stdlib=$(jarpath org.jetbrains.kotlin kotlin-stdlib 2.1.20)
  compiler="$stdlib"
  for dep in kotlin-compiler-embeddable kotlin-script-runtime kotlin-daemon-embeddable; do
    compiler+=":$(jarpath org.jetbrains.kotlin "$dep" 2.1.20)"
  done
  compiler+=":$(jarpath org.jetbrains.kotlin kotlin-reflect 1.6.10)"
  compiler+=":$(jarpath org.jetbrains.intellij.deps trove4j 1.0.20200330)"
  compiler+=":$(jarpath org.jetbrains.kotlinx kotlinx-coroutines-core-jvm 1.8.0)"
  compiler+=":$(jarpath org.jetbrains annotations 13.0)"
  java -cp "$compiler" org.jetbrains.kotlin.cli.jvm.K2JVMCompiler -jvm-target 17 -no-stdlib -no-reflect \
    -Xfriend-paths="$classes" -classpath "$classes:$config:$stdlib" -d "$replay" "$lab/Peer.kt" "$lab/Adapter$variant.kt"
  jar cf "$output/peer-$variant.jar" -C "$classes" . -C "$replay" com/drivebench/controller -C "$config" .
done
cp "$stdlib" "$output/kotlin-stdlib.jar"
