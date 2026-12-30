#!/bin/sh
# The phones' release assets, one entry point:
#
#   [HPENGINE_UPDATE_KEY=<file>] [HPENGINE_ANDROID_KEYSTORE=<file>] sh hpengine/packaging/make_phones.sh [--out <dir>] [ios|android ...]
#       Default: both, into .artifacts/phone-release.
#       <dir>/HPEngine-ios.ipa       unsigned (hpengine/ios/build-ipa.sh, which checks it)
#       <dir>/HPEngine-android.apk   hpengine/android/build-apk.sh, checked here
#       <dir>/<name>.sig             Ed25519, the key and format of the desktop archives (launcher/update_sign.swift)
#
# HPENGINE_UPDATE_KEY = the release Ed25519 private key file; without it no .sig is made (a warning, as make_launcher.sh).
# HPENGINE_ANDROID_KEYSTORE = the release keystore (build-apk.sh); without it the APK is signed with this machine's debug
# key (a warning): such an APK must not be published, an update signed with another key does not install over it.
# Both builds take their toolchains from .artifacts (the headers of build-simulator.sh and build-apk.sh). Needs a Mac.
# Version: launcher/VERSION.
set -eu
repo=$(CDPATH= cd -- "$(dirname -- "$0")/../.." && pwd)
out="$repo/.artifacts/phone-release"
if [ "${1:-}" = --out ]; then
    [ $# -ge 2 ] || { echo "error: --out without a directory" >&2; exit 1; }
    out=$2; shift 2
fi
[ $# -gt 0 ] || set -- ios android
for p in "$@"; do
    case "$p" in ios|android) ;; *) echo "usage: make_phones.sh [--out <dir>] [ios|android ...]" >&2; exit 1 ;; esac
done
mkdir -p "$out"
out=$(CDPATH= cd -- "$out" && pwd)
fail() { echo "FAILED: $*" >&2; exit 1; }
sign() { xcrun swift "$repo/launcher/update_sign.swift" "$@"; }
version=$(cut -d- -f1 "$repo/launcher/VERSION")
code=$(echo "$version" | awk -F. '{ print $1 * 10000 + $2 * 100 + $3 }')

if [ -n "${HPENGINE_UPDATE_KEY:-}" ]; then sign pub "$HPENGINE_UPDATE_KEY" > /dev/null || fail "HPENGINE_UPDATE_KEY: not a key"
else echo "WARNING: HPENGINE_UPDATE_KEY not set — the phone files are not signed (no .sig)" >&2; fi

work=$(mktemp -d "${TMPDIR:-/tmp}/hpengine-phones.XXXXXX")
trap 'rm -rf "$work"' EXIT

android() {
    apk="$out/HPEngine-android.apk"
    rm -f "$apk" "$apk.sig"
    [ -n "${HPENGINE_ANDROID_KEYSTORE:-}" ] \
        || echo "WARNING: HPENGINE_ANDROID_KEYSTORE not set — the APK is signed with the debug key: do NOT publish it" >&2
    log="$repo/.artifacts/android/build-release.log"
    sh "$repo/hpengine/android/build-apk.sh" --no-incremental -p:DebugType=none -p:DebugSymbols=false "-p:PathMap=$repo=/_/" \
        > "$log" 2>&1 || { tail -40 "$log" >&2; fail "build-apk.sh (log: $log)"; }
    built="$repo/.artifacts/android/apk"
    cp "$built/org.hpengine.android-Signed.apk" "$apk"
    # Content. The assemblies are compressed inside the APK, so the project's own are also scanned as built.
    mkdir "$work/apk" "$work/own"
    unzip -q "$apk" -d "$work/apk" || fail "the APK does not read back"
    chmod -R u+rwX "$work/apk"   # some of an APK's entries are stored without read permission: the scan must see them
    cp "$built/HPEngine.dll" "$built/HP1.Core.dll" "$work/own/"
    sh "$repo/hpengine/packaging/publish.sh" --names "$work/apk" || exit 1
    sh "$repo/hpengine/packaging/publish.sh" --scan "$work/apk" || exit 1
    sh "$repo/hpengine/packaging/publish.sh" --scan "$work/own" || exit 1
    tools="$repo/.artifacts/android/sdk/build-tools/37.0.0"
    badging=$("$tools/aapt2" dump badging "$apk" | grep '^package:') || fail "aapt2"
    case "$badging" in
        *"name='org.hpengine.android' versionCode='$code' versionName='$version'"*) ;;
        *) fail "expected org.hpengine.android $version ($code): $badging" ;;
    esac
    : "${JAVA_HOME:=$(/usr/libexec/java_home 2>/dev/null || :)}"
    export JAVA_HOME
    cert=$("$tools/apksigner" verify --print-certs "$apk" 2>/dev/null | sed -n 's/.*certificate SHA-256 digest: //p' | head -1)
    [ -n "$cert" ] || fail "apksigner: the APK's signature does not verify"
    # The permanent release certificate (public; DECISIONS 2026-12-29 "Android release key").
    if [ -n "${HPENGINE_ANDROID_KEYSTORE:-}" ]; then
        [ "$cert" = 3a600d8985509a402976faf921f470814f14014e55722dfca07adba6444b27bb ] || fail "not the release certificate: $cert"
    fi
    echo "APK certificate SHA-256 $cert"
}

for p in "$@"; do
    case "$p" in
        ios)
            rm -f "$out/HPEngine-ios.ipa" "$out/HPEngine-ios.ipa.sig"
            sh "$repo/hpengine/ios/build-ipa.sh" --out "$out" || exit 1
            file="$out/HPEngine-ios.ipa" ;;
        android)
            android
            file="$out/HPEngine-android.apk" ;;
    esac
    if [ -n "${HPENGINE_UPDATE_KEY:-}" ]; then sign sign "$HPENGINE_UPDATE_KEY" "$file" || fail "signing $file"; fi
    printf '%s\n  version %s (%s), %s bytes\n  SHA-256 %s\n' "$file" "$version" "$code" "$(wc -c < "$file" | tr -d ' ')" "$(shasum -a 256 "$file" | cut -d' ' -f1)"
done
