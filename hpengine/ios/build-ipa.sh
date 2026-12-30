#!/bin/sh
# Usage: build-ipa.sh [--out <dir>]   -> <dir>/HPEngine-ios.ipa (default <dir>: .artifacts/phone-release)
# The Release app for an iPhone / iPad (arm64), built by the Xcode target WITHOUT signing, packed as Payload/HPEngine.app
# and checked: no game files, no sources or debug symbols, no personal data of the build machine, no provisioning profile,
# no development team. Builds what build-simulator.sh builds (its header: the .NET SDK and iOS workload in
# .artifacts/ios-simulator, HPENGINE_IOS_BOOTSTRAP, HPENGINE_IOS_ANY_XCODE); needs a Mac with Xcode.
#
# Installing an unsigned .ipa: iOS does not run it as it is. A sideloading tool on a computer (or on the device) signs it
# again with the user's own Apple ID and installs it; with a free Apple ID that signature lasts 7 days, after which the
# app has to be signed and installed again (over the old one: deleting the app deletes its game folders and saves).
# The file carries no entitlements (hpengine/ios/HPEngine.entitlements: more memory), so the app gets them only if the
# tool and the account add them.
set -eu
repo=$(CDPATH= cd -- "$(dirname -- "$0")/../.." && pwd)
out="$repo/.artifacts/phone-release"
if [ "${1:-}" = --out ]; then
    [ $# -ge 2 ] || { echo "error: --out without a directory" >&2; exit 1; }
    out=$2; shift 2
fi
[ $# -eq 0 ] || { echo "usage: build-ipa.sh [--out <dir>]" >&2; exit 1; }
mkdir -p "$out"
out=$(CDPATH= cd -- "$out" && pwd)
fail() { echo "FAILED: $*" >&2; exit 1; }

derived="$repo/.artifacts/xcode-ipa"
log="$repo/.artifacts/xcodebuild-ipa.log"
rm -rf "$derived" "$repo/.artifacts/ios-simulator/app-ios-arm64"
# The command line wins over Signing.xcconfig and a developer's Signing.local.xcconfig: no team, the public identifier.
HPENGINE_RELEASE=1 xcodebuild -project "$repo/hpengine/ios/HPEngine.xcodeproj" -scheme HPEngine -configuration Release \
    -destination generic/platform=iOS -derivedDataPath "$derived" \
    CODE_SIGNING_ALLOWED=NO CODE_SIGNING_REQUIRED=NO CODE_SIGN_IDENTITY= DEVELOPMENT_TEAM= \
    PRODUCT_BUNDLE_IDENTIFIER=org.hpengine.ios build > "$log" 2>&1 || { tail -40 "$log" >&2; fail "xcodebuild (log: $log)"; }
built="$derived/Build/Products/Release-iphoneos/HPEngine.app"
[ -f "$built/Info.plist" ] || fail "no app at $built"

work=$(mktemp -d "${TMPDIR:-/tmp}/hpengine-ipa.XXXXXX")
trap 'rm -rf "$work"' EXIT
mkdir "$work/Payload"
app="$work/Payload/HPEngine.app"
ditto --noextattr --noqtn "$built" "$app"
# A signature a bundled framework came with names its publisher's team; the sideloading tool signs everything anew.
find "$app" -name _CodeSignature -type d -prune -exec rm -rf {} +
find "$app" -type f | while IFS= read -r f; do
    case "$(file -b "$f")" in Mach-O*) codesign --remove-signature "$f" 2>/dev/null || : ;; esac
done

# SDL's own read-me files in its framework (the licence texts of the app are in About).
rm -f "$app/Frameworks/SDL3.framework/README.md" "$app/Frameworks/SDL3.framework/INSTALL.md"

plist() { /usr/libexec/PlistBuddy -c "Print :$1" "$app/Info.plist"; }
version=$(cut -d- -f1 "$repo/launcher/VERSION")
code=$(echo "$version" | awk -F. '{ print $1 * 10000 + $2 * 100 + $3 }')
[ "$(plist CFBundleIdentifier)" = org.hpengine.ios ] || fail "bundle identifier $(plist CFBundleIdentifier)"
[ "$(plist CFBundleShortVersionString)" = "$version" ] || fail "version $(plist CFBundleShortVersionString), launcher/VERSION $version"
[ "$(plist CFBundleVersion)" = "$code" ] || fail "build number $(plist CFBundleVersion), expected $code"
exe="$app/$(plist CFBundleExecutable)"
[ "$(lipo -archs "$exe")" = arm64 ] || fail "architectures: $(lipo -archs "$exe")"
xcrun vtool -show-build "$exe" | grep -Eq 'platform (IOS|2)$' || fail "the executable is not built for iOS"
[ -s "$app/Frameworks/SDL3.framework/SDL3" ] || fail "no SDL3.framework"
[ -z "$(find "$app" -name '*.mobileprovision')" ] || fail "a provisioning profile in the app"
find "$app" -type f | while IFS= read -r f; do
    case "$(file -b "$f")" in
        Mach-O*) if codesign -dv "$f" 2>&1 | grep -q '^TeamIdentifier=[A-Z0-9]'; then echo "$f"; fi ;;
    esac
done > "$work/signed"
[ ! -s "$work/signed" ] || fail "signed with a development team: $(cat "$work/signed")"
sh "$repo/hpengine/packaging/publish.sh" --names "$app" || exit 1
sh "$repo/hpengine/packaging/publish.sh" --scan "$app" || exit 1

ipa="$out/HPEngine-ios.ipa"
rm -f "$ipa" "$ipa.sig"
(cd "$work" && zip -qry -X "$ipa" Payload) || fail "zip"
unzip -tq "$ipa" > /dev/null || fail "the .ipa does not read back"
printf 'IPA: %s\n  version %s (%s), %s bytes\n  SHA-256 %s\n' "$ipa" "$version" "$code" "$(wc -c < "$ipa" | tr -d ' ')" "$(shasum -a 256 "$ipa" | cut -d' ' -f1)"
