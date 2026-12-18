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

verification="$(cd "$(dirname "$0")" && pwd)"
source "$verification/preview-options.sh"
cat > "$RUNNER_TEMP/reconnect-test.gradle" <<'GRADLE'
gradle.beforeProject { project ->
    project.pluginManager.withPlugin('com.android.application') {
        project.androidComponents.finalizeDsl { android ->
            android.testBuildType = "previewRelease"
        }
    }
}
GRADLE
mkdir -p "$RUNNER_TEMP/candidate"
(
  cd android
  if [[ ${DIGITAL_DELIVERY:-false} == true ]]; then
    sh ./gradlew --no-daemon "${flags[@]}" assemblePreviewRelease
  elif [[ ${COCKPIT_CHECKS:-false} == true ]]; then
    sh ./gradlew --no-daemon -I "$RUNNER_TEMP/reconnect-test.gradle" "${flags[@]}" \
      testPreviewReleaseUnitTest --tests '*CockpitGuidanceTest' --tests '*CockpitReadoutScheduleTest' \
      --tests '*HubLayoutGeometryTest' assemblePreviewRelease
  else
    sh ./gradlew --no-daemon -I "$RUNNER_TEMP/reconnect-test.gradle" "${flags[@]}" \
      testPreviewReleaseUnitTest --tests '*ReceiverIdentityTest' assemblePreviewRelease
    python3 -c 'import glob,xml.etree.ElementTree as E; t=E.parse(glob.glob("app/build/test-results/testPreviewReleaseUnitTest/*ReceiverIdentityTest.xml")[0]).getroot(); assert t.get("tests")=="1" and t.get("skipped")=="0"'
  fi
  cp app/build/outputs/apk/previewRelease/app-previewRelease.apk "$RUNNER_TEMP/candidate/$CANDIDATE_APK"
  cp app/build/generated/source/buildConfig/previewRelease/com/drivebench/controller/BuildConfig.java "$RUNNER_TEMP/candidate-flags.java"
)
sdk="$ANDROID_HOME/build-tools/35.0.0"
verify() {
  local apk="$1" code="$2" version="$3" badging manifest
  local certificates
  certificates="$("$sdk/apksigner" verify --print-certs "$apk")" || return 1
  mapfile -t signers < <(sed -n 's/^Signer #[0-9][0-9]* certificate SHA-256 digest: //p' <<< "$certificates")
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
    python3 "$verification/check-preview-dex.py" "$sdk/dexdump" "$apk" "$revision" "$version" "$code"
    printf '%s\n' "$revision" > SOURCE_COMMIT.txt
    sha256sum "$apk" | tee SHA256SUMS.txt
    printf '::notice title=Signed Android %s SHA-256::%s\n' "$dir" "$(cat SHA256SUMS.txt)"
  )
}
if [[ -z ${CANDIDATE_VERSION_CODE:-} ]]; then
  CANDIDATE_VERSION_CODE=$(jq -er '.elements | select(length == 1) | .[0].versionCode' android/app/build/outputs/apk/previewRelease/output-metadata.json)
fi
record candidate "$CANDIDATE_APK" "$CANDIDATE_VERSION_CODE" "${CANDIDATE_VERSION_NAME:?}" "$GITHUB_SHA"
