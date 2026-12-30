#!/bin/sh
# Usage: run-emulator.sh [game folder] [engine arguments...]
# Starts the headless emulator (no window), installs the APK of build-apk.sh, copies the game folder (an installed PC
# Harry Potter 1: System, Maps, Music, Sounds, Textures) into the app's folder on the shared storage as hp1 on first use
# (the start screen takes it from there; the folder picker's route is tools/mobile/android_check.py) and starts the app:
# without engine arguments the start screen, with --root <folder in the emulator> ... that game directly.
# A spike (DECISIONS 2026-12-28 "Android target"). Needs in .artifacts/android/sdk also: emulator and
# system-images;android-36;google_apis;arm64-v8a (sdkmanager), and the device made once:
#   avdmanager create avd -n hpengine -k "system-images;android-36;google_apis;arm64-v8a" -d pixel_7
# Screenshot: adb -s emulator-5584 exec-out screencap -p > shot.png. Log: adb -s emulator-5584 logcat -s DOTNET SDL.
# Stop: adb -s emulator-5584 emu kill; adb kill-server (both with ANDROID_ADB_SERVER_PORT=5057).
set -eu
repo=$(CDPATH= cd -- "$(dirname -- "$0")/../.." && pwd)
build_dir="$repo/.artifacts/android"
sdk="$build_dir/sdk"
: "${JAVA_HOME:=$(/usr/libexec/java_home 2>/dev/null || :)}"
# Its own adb server and emulator port, so another Android session on the machine is not touched.
export JAVA_HOME ANDROID_SDK_ROOT="$sdk" ANDROID_HOME="$sdk" ANDROID_AVD_HOME="$build_dir/avd" \
    ANDROID_USER_HOME="$build_dir/android-user" ANDROID_EMULATOR_HOME="$build_dir/android-user" ANDROID_ADB_SERVER_PORT=5057
adb() { "$sdk/platform-tools/adb" -s emulator-5584 "$@"; }
id=org.hpengine.android
files=/sdcard/Android/data/$id/files

if ! adb get-state >/dev/null 2>&1; then
    # macOS: the emulator's default host Vulkan driver (KosmicKrisp, emulator 37.3.10) never answers the first
    # vkGetFenceStatus after a present and the app hangs with a black screen; MoltenVK on the same GPU works.
    ANDROID_EMU_VK_SELECT_ICD=moltenvk nohup "$sdk/emulator/emulator" -avd hpengine -no-window -no-audio -no-boot-anim \
        -no-snapshot -cores 4 -memory 6144 -port 5584 -gpu host > "$build_dir/emulator.log" 2>&1 &
    echo "emulator pid $!"
    adb wait-for-device
    until [ "$(adb shell getprop sys.boot_completed 2>/dev/null | tr -d '\r')" = 1 ]; do sleep 3; done
    adb shell settings put secure immersive_mode_confirmations confirmed   # no "Viewing full screen" sheet over the game
fi
adb install -r "$build_dir/apk/$id-Signed.apk"
if [ $# -gt 0 ] && [ -d "$1" ]; then
    game=$1; shift
    if ! adb shell "[ -d $files/hp1/System ]"; then
        # The app must create its own folder first; files pushed by adb belong to the shell user, so root hands them over.
        adb shell am start -W -n $id/.HPEngineActivity >/dev/null; sleep 3; adb shell am force-stop $id
        adb root >/dev/null; sleep 3; adb wait-for-device
        adb shell "mkdir -p $files/hp1"
        for d in System Maps Music Sounds Textures; do adb push "$game/$d" "$files/hp1/" | tail -1; done
        adb shell "chown -R \$(stat -c %u /data/data/$id):ext_data_rw $files/hp1"
    fi
fi
# Engine arguments go in as a string array extra: --map,Lev_Tut1,--quit-after,60
if [ $# -gt 0 ]; then
    list=$(printf '%s,' "$@"); adb shell "am start -W -n $id/.HPEngineActivity --esa args '${list%,}'"
else
    adb shell am start -W -n $id/.HPEngineActivity
fi
