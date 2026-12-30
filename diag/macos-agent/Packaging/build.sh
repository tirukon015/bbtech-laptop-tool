#!/usr/bin/env bash
# Builds "BBTECH DIAG.app" for Apple silicon and Intel. Run on a Mac with Xcode.
#   EXTRA_ORIGIN=https://name.vercel.app   also allow this website (for a test build before the domain works)
#   SIGN_IDENTITY="Developer ID Application: ..."   sign for distribution; without it the app is only ad-hoc signed
#   NOTARY_PROFILE=<name>                   notarize with a stored notarytool profile (needs SIGN_IDENTITY)
set -euo pipefail
cd "$(dirname "$0")/.."
app="dist/BBTECH DIAG.app"; rm -rf dist; mkdir -p "$app/Contents/MacOS" "$app/Contents/Resources"
swift build -c release --arch arm64 --arch x86_64
cp "$(swift build -c release --arch arm64 --arch x86_64 --show-bin-path)/bbtech-diag-agent" "$app/Contents/MacOS/"
cp Packaging/Info.plist "$app/Contents/"
if [ -n "${EXTRA_ORIGIN:-}" ]; then
  [[ "$EXTRA_ORIGIN" =~ ^https://[a-z0-9.-]+$ ]] || { echo "EXTRA_ORIGIN must be https://host"; exit 1; }
  /usr/libexec/PlistBuddy -c "Add :BBTechAllowedOrigins: string $EXTRA_ORIGIN" "$app/Contents/Info.plist"
fi
icon=../../src/BBTech.LaptopTool/Assets/Branding/logo-master.png; set=$(mktemp -d)/AppIcon.iconset; mkdir "$set"
for s in 16 32 128 256 512; do sips -z $s $s "$icon" --out "$set/icon_${s}x${s}.png" >/dev/null; sips -z $((s*2)) $((s*2)) "$icon" --out "$set/icon_${s}x${s}@2x.png" >/dev/null; done
iconutil -c icns "$set" -o "$app/Contents/Resources/AppIcon.icns"
if [ -n "${SIGN_IDENTITY:-}" ]; then codesign --force --options runtime --timestamp --sign "$SIGN_IDENTITY" "$app"; else codesign --force --sign - "$app"; echo "NOT signed for distribution: macOS will block this build on other Macs."; fi
codesign --verify --strict --verbose=2 "$app"; lipo -archs "$app/Contents/MacOS/bbtech-diag-agent"
zip="dist/BBTECH-DIAG-agent-1.0.0.zip"; ditto -c -k --keepParent "$app" "$zip"
if [ -n "${NOTARY_PROFILE:-}" ]; then
  xcrun notarytool submit "$zip" --keychain-profile "$NOTARY_PROFILE" --wait
  xcrun stapler staple "$app"; spctl --assess --type execute --verbose "$app"; ditto -c -k --keepParent "$app" "$zip"
fi
shasum -a 256 "$zip"
