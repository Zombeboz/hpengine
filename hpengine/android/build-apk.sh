#!/bin/sh
# Usage: build-apk.sh   -> .artifacts/android/apk/org.hpengine.android-Signed.apk (arm64-v8a, Release; signed with the debug key,
#   or with the release key when HPENGINE_ANDROID_KEYSTORE names its keystore)
# A spike (DECISIONS 2026-12-28 "Android target"). Everything it needs lives in .artifacts/android, nothing system-wide:
#   dotnet/  .NET SDK 11.0.100 + the android workload (workload set 11.0.100.1)
#   sdk/     Android SDK: platform-tools, build-tools;37.0.0, platforms;android-37.0 (+ emulator and a system image to run it)
# and a JDK 21-25 (JAVA_HOME, else /usr/libexec/java_home).
# HPENGINE_ANDROID_BOOTSTRAP=1 lets it download them: Microsoft's dotnet-install.sh (run unverified), the workload from NuGet,
# Google's command-line tools (SHA-256 checked) and SDK packages (this accepts the Android SDK licences).
set -eu
repo=$(CDPATH= cd -- "$(dirname -- "$0")/../.." && pwd)
build_dir="$repo/.artifacts/android"
mkdir -p "$build_dir"
bootstrap=${HPENGINE_ANDROID_BOOTSTRAP:-}
: "${JAVA_HOME:=$(/usr/libexec/java_home 2>/dev/null || :)}"
[ -n "$JAVA_HOME" ] || { echo "error: no JDK; set JAVA_HOME to a JDK 21-25" >&2; exit 1; }
export JAVA_HOME

dotnet="$build_dir/dotnet/dotnet"
if [ ! -d "$build_dir/dotnet/sdk/11.0.100" ]; then
    if [ "$bootstrap" != 1 ]; then
        echo "error: no .NET SDK 11.0.100 in $build_dir/dotnet (dotnet-install.sh --version 11.0.100 --install-dir" >&2
        echo "$build_dir/dotnet), or rerun with HPENGINE_ANDROID_BOOTSTRAP=1 to download it." >&2
        exit 1
    fi
    curl -fsSL --retry 2 https://dot.net/v1/dotnet-install.sh -o "$build_dir/dotnet-install.sh"
    bash "$build_dir/dotnet-install.sh" --version 11.0.100 --architecture arm64 --install-dir "$build_dir/dotnet"
fi
printf '%s\n' '{"sdk":{"version":"11.0.100","rollForward":"disable"}}' > "$build_dir/global.json"
cd "$build_dir"
export DOTNET_CLI_HOME="$build_dir/cli" NUGET_PACKAGES="$build_dir/nuget" DOTNET_CLI_TELEMETRY_OPTOUT=1
if [ "$bootstrap" = 1 ]; then
    "$dotnet" workload install android --version 11.0.100.1
elif ! "$dotnet" workload list | grep -q '^android '; then
    echo "error: the android workload is missing: $dotnet workload install android --version 11.0.100.1 (or HPENGINE_ANDROID_BOOTSTRAP=1)" >&2
    exit 1
fi

sdk="$build_dir/sdk"
if [ ! -d "$sdk/platforms/android-37.0" ] || [ ! -d "$sdk/build-tools/37.0.0" ] || [ ! -d "$sdk/platform-tools" ]; then
    if [ "$bootstrap" != 1 ]; then
        echo "error: the Android SDK in $sdk lacks platform-tools, build-tools;37.0.0 or platforms;android-37.0" >&2
        echo "(sdkmanager --sdk_root=$sdk ...), or rerun with HPENGINE_ANDROID_BOOTSTRAP=1 to download them." >&2
        exit 1
    fi
    if [ ! -x "$sdk/cmdline-tools/latest/bin/sdkmanager" ]; then
        archive="$build_dir/cmdline-tools.zip"
        curl -fsSL --retry 2 https://dl.google.com/android/repository/commandlinetools-mac-13114758_latest.zip -o "$archive"
        printf '%s  %s\n' 5673201e6f3869f418eeed3b5cb6c4be7401502bd0aae1b12a29d164d647a54e "$archive" | shasum -a 256 -c
        mkdir -p "$sdk/cmdline-tools"
        unzip -q -o "$archive" -d "$sdk/cmdline-tools"
        mv "$sdk/cmdline-tools/cmdline-tools" "$sdk/cmdline-tools/latest"
    fi
    yes | "$sdk/cmdline-tools/latest/bin/sdkmanager" --sdk_root="$sdk" platform-tools "build-tools;37.0.0" "platforms;android-37.0" > "$build_dir/sdkmanager.log" 2>&1
fi

out="$build_dir/apk"
# Release signing (DECISIONS 2026-12-29 "Android release key"): HPENGINE_ANDROID_KEYSTORE names the keystore file (alias
# hpengine); its password comes from HPENGINE_ANDROID_KEYSTORE_PASS, else on macOS from the Keychain item
# hpengine-android-keystore. Neither is ever written to the tree or printed. Without the variable: the debug key.
if [ -n "${HPENGINE_ANDROID_KEYSTORE:-}" ]; then
    test -f "$HPENGINE_ANDROID_KEYSTORE" || { echo "error: no keystore at HPENGINE_ANDROID_KEYSTORE" >&2; exit 1; }
    if [ -z "${HPENGINE_ANDROID_KEYSTORE_PASS:-}" ]; then
        HPENGINE_ANDROID_KEYSTORE_PASS=$(security find-generic-password -s hpengine-android-keystore -a hpengine -w) \
            || { echo "error: no HPENGINE_ANDROID_KEYSTORE_PASS and no Keychain item hpengine-android-keystore" >&2; exit 1; }
    fi
    export HPENGINE_ANDROID_KEYSTORE_PASS
    set -- "$@" -p:AndroidKeyStore=true -p:AndroidSigningKeyStore="$HPENGINE_ANDROID_KEYSTORE" -p:AndroidSigningKeyAlias=hpengine \
        -p:AndroidSigningStorePass=env:HPENGINE_ANDROID_KEYSTORE_PASS -p:AndroidSigningKeyPass=env:HPENGINE_ANDROID_KEYSTORE_PASS
fi
"$dotnet" build "$repo/hpengine/HPEngine.csproj" -c Release -p:BuildForAndroid=true \
    -p:AndroidSdkDirectory="$sdk" -p:JavaSdkDirectory="$JAVA_HOME" -o "$out" "$@"
apk="$out/org.hpengine.android-Signed.apk"
test -f "$apk"
printf 'APK: %s\n' "$apk"
