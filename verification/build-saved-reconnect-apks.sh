#!/usr/bin/env bash
set -euo pipefail

for key in DRIVEBENCH_PREVIEW_KEYSTORE_B64 DRIVEBENCH_PREVIEW_STORE_PASSWORD DRIVEBENCH_PREVIEW_KEY_ALIAS DRIVEBENCH_PREVIEW_KEY_PASSWORD; do
  test -n "${!key}"
done
umask 077
export DRIVEBENCH_PREVIEW_KEYSTORE="$(mktemp "$RUNNER_TEMP/android-key.XXXXXXXX")"
trap 'rm -f "$DRIVEBENCH_PREVIEW_KEYSTORE"' EXIT
printf '%s' "$DRIVEBENCH_PREVIEW_KEYSTORE_B64" | base64 --decode > "$DRIVEBENCH_PREVIEW_KEYSTORE"
unset DRIVEBENCH_PREVIEW_KEYSTORE_B64

flags=(-PdrivebenchPhase6=true -PdrivebenchUsbCorrection=true -PdrivebenchInputDiagnostics=true
  -PdrivebenchGyroInput=true -PdrivebenchGravityFeedback=true -PdrivebenchFeedbackPrecision=true
  -PdrivebenchPostureReacquisition=true -PdrivebenchPhase10=true)
cat > "$RUNNER_TEMP/reconnect-test.gradle" <<'GRADLE'
gradle.beforeProject { project ->
    project.pluginManager.withPlugin('com.android.application') {
        project.androidComponents.finalizeDsl { android ->
            android.testBuildType = "previewRelease"
        }
    }
}
GRADLE
mkdir -p "$RUNNER_TEMP/candidate" "$RUNNER_TEMP/restoration"
(
  cd android
  sh ./gradlew --no-daemon -I "$RUNNER_TEMP/reconnect-test.gradle" "${flags[@]}" \
    testPreviewReleaseUnitTest lintPreviewRelease assemblePreviewRelease assemblePreviewReleaseAndroidTest
  cp app/build/outputs/apk/previewRelease/app-previewRelease.apk "$RUNNER_TEMP/candidate/$CANDIDATE_APK"
  cp app/build/outputs/apk/androidTest/previewRelease/*.apk "$RUNNER_TEMP/reconnect-instrumentation.apk"
  cp app/build/generated/source/buildConfig/previewRelease/com/drivebench/controller/BuildConfig.java "$RUNNER_TEMP/candidate-flags.java"
)
rollback_source="${ROLLBACK_SOURCE:-${PHASE10_SOURCE:-}}"
test -n "$rollback_source"
export ROLLBACK_VERSION_CODE="${ROLLBACK_VERSION_CODE:-83}"
git worktree add --detach "$RUNNER_TEMP/exact-restoration" "$rollback_source"
cat > "$RUNNER_TEMP/restoration.gradle" <<'GRADLE'
gradle.beforeProject { project ->
    project.pluginManager.withPlugin('com.android.application') {
        project.androidComponents.finalizeDsl { android ->
            android.defaultConfig.versionCode = System.getenv('ROLLBACK_VERSION_CODE').toInteger()
        }
    }
}
GRADLE
(
  cd "$RUNNER_TEMP/exact-restoration/android"
  GITHUB_SHA="$rollback_source" sh ./gradlew --no-daemon -I "$RUNNER_TEMP/restoration.gradle" "${flags[@]}" assemblePreviewRelease
  cp app/build/outputs/apk/previewRelease/app-previewRelease.apk "$RUNNER_TEMP/restoration/$RESTORATION_APK"
  cp app/build/generated/source/buildConfig/previewRelease/com/drivebench/controller/BuildConfig.java "$RUNNER_TEMP/restoration-flags.java"
  git diff --exit-code "$rollback_source" -- .
)

sdk="$ANDROID_HOME/build-tools/35.0.0"
verify() {
  local apk="$1" code="$2" version="$3" badging manifest
  mapfile -t signers < <("$sdk/apksigner" verify --print-certs "$apk" | sed -n 's/^Signer #[0-9][0-9]* certificate SHA-256 digest: //p')
  [[ ${#signers[@]} == 1 && ${signers[0]} == dc53ee70c0f322e8417a77c34e0dae4dcaf72806c34fa607e7742d30120f2c6c ]] || return 1
  badging="$("$sdk/aapt" dump badging "$apk")" || return 1
  grep -Fq "package: name='com.drivebench.controller.preview' versionCode='$code' versionName='$version'" <<< "$badging" || return 1
  ! grep -q application-debuggable <<< "$badging" || return 1
  manifest="$("$sdk/aapt" dump xmltree "$apk" AndroidManifest.xml)" || return 1
  ! grep -Eq 'ArtLabActivity|android:testOnly|E: instrumentation' <<< "$manifest"
}
record() {
  local dir="$1" apk="$2" code="$3" version="$4" revision="$5"
  (
    cd "$RUNNER_TEMP/$dir"
    if ! verify "$apk" "$code" "$version"; then
      printf 'DriveBench APK verification failed for %s version %s (%s).\n' "$dir" "$version" "$code" >&2
      exit 1
    fi
    for setting in 'MINIMAL_DIAGNOSTICS = true' 'FLIGHT_RECORDER = false' 'ART_ENGINEERING = false' 'WIFI_LOW_LATENCY = true' "SOURCE_REVISION = \"$revision\""; do
      if ! grep -Fq "$setting;" "$RUNNER_TEMP/$dir-flags.java"; then
        printf 'DriveBench APK verification failed for %s build flag %s.\n' "$dir" "$setting" >&2
        exit 1
      fi
    done
    printf '%s\n' "$revision" > SOURCE_COMMIT.txt
    sha256sum "$apk" | tee SHA256SUMS.txt
    printf '::notice title=Signed Android %s SHA-256::%s\n' "$dir" "$(cat SHA256SUMS.txt)"
  )
}
record candidate "$CANDIDATE_APK" "${CANDIDATE_VERSION_CODE:-82}" "${CANDIDATE_VERSION_NAME:-0.3.70-saved-reconnect}" "$GITHUB_SHA"
record restoration "$RESTORATION_APK" "$ROLLBACK_VERSION_CODE" "${ROLLBACK_VERSION_NAME:-0.3.68-android-allocations}" "$rollback_source"
