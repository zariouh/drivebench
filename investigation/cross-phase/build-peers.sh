#!/usr/bin/env bash
set -euo pipefail
lab=$(cd "$(dirname "$0")" && pwd)
output=$1
temp=$2
mkdir -p "$output"
jna="$output/jna-5.17.0.jar"
curl -fsSL --retry 2 -o "$jna" https://repo.maven.apache.org/maven2/net/java/dev/jna/jna/5.17.0/jna-5.17.0.jar
echo "b3a9408e7c51e08ef0e3bfcc08f443f6ec0f6191ba8cd7c18d53d2b22e5bdbc0  $jna" | sha256sum -c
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
  # Substitute only the blocking wait primitive in the replay copy of the exact pacing source.
  pacing=app/src/main/java/com/drivebench/controller/UdpPacing.kt
  test "$(grep -Fc 'LockSupport.parkNanos(remaining)' "$pacing")" = 1
  sed 's/LockSupport.parkNanos(remaining)/ReplayWait.untilRemaining(remaining)/' "$pacing" > "$temp/UdpPacing-$variant.kt"
  sed -i '1i @file:JvmName("UdpPacingKt")' "$temp/UdpPacing-$variant.kt"
  mkdir -p "$replay"
  cp -r "$classes/." "$replay/"
  java -cp "$compiler" org.jetbrains.kotlin.cli.jvm.K2JVMCompiler -jvm-target 17 -no-stdlib -no-reflect \
    -Xfriend-paths="$classes" -classpath "$classes:$config:$stdlib:$jna" -d "$replay" "$lab/Peer.kt" "$lab/Adapter$variant.kt" "$lab/ReplayWait.kt" "$temp/UdpPacing-$variant.kt"
  jar cf "$output/peer-$variant.jar" -C "$replay" com/drivebench/controller -C "$config" .
done
cp "$stdlib" "$output/kotlin-stdlib.jar"
