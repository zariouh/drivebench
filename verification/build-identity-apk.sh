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
sdk="$ANDROID_HOME/build-tools/35.0.0"
verify() {
  local apk="$1" code="$2" version="$3" badging manifest
  local certificates
  certificates="$("$sdk/apksigner" verify --print-certs "$apk")" || return 1
  mapfile -t signers < <(sed -n 's/^Signer #[0-9][0-9]* certificate SHA-256 digest: //p' <<< "$certificates")
  [[ ${#signers[@]} == 1 && ${signers[0]} == dc53ee70c0f322e8417a77c34e0dae4dcaf72806c34fa607e7742d30120f2c6c ]] || return 1
  badging="$("$sdk/aapt" dump badging "$apk")" || return 1
  grep -Fq "package: name='com.drivebench.controller.preview' versionCode='$code' versionName='$version'" <<< "$badging" || return 1
  if grep -q application-debuggable <<< "$badging"; then return 1; fi
  manifest="$("$sdk/aapt" dump xmltree "$apk" AndroidManifest.xml)" || return 1
  ! grep -Eq 'android:testOnly|E: instrumentation' <<< "$manifest"
}
revision="$(git rev-parse HEAD)"
test -z "${GITHUB_SHA:-}" || test "$revision" = "$GITHUB_SHA"
(cd android && bash gradlew --no-daemon :app:assemblePreviewRelease)
apk=android/app/build/outputs/apk/previewRelease/app-previewRelease.apk
verify "$apk" 106 0.4.0
sha256sum "$apk"
