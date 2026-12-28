#!/usr/bin/env bash
# Builds LiveBackdrop.app for Apple Silicon Macs, and a zip of it in artifacts/.
#
#   scripts/build-mac.sh [version]
#
# Signing, all optional (without them the app is signed ad hoc: it runs on
# this Mac, but macOS won't load the camera unless SIP is off and
# `systemextensionsctl developer on`):
#   APPLE_TEAM_ID        your 10-character Team ID
#   MAC_SIGN_IDENTITY    e.g. "Developer ID Application: Your Name (TEAMID)" (in the keychain)
#   MAC_APP_PROFILE      Developer ID provisioning profile for the app (allows installing the camera)
#   MAC_EXT_PROFILE      ... and for the camera extension, if you made one
# Notarisation, optional (needs signing): an App Store Connect API key
#   NOTARY_KEY_PATH, NOTARY_KEY_ID, NOTARY_ISSUER
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
VERSION="${1:-$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "$ROOT/Directory.Build.props" | head -1)}"
APP_ID="io.github.gmoyle.livebackdrop"
EXT_ID="$APP_ID.camera"
TEAM="${APPLE_TEAM_ID:-UNSIGNED}"
GROUP="$TEAM.$APP_ID"
TARGET="arm64-apple-macos13.0"
OUT="$ROOT/artifacts/mac"
APP="$OUT/LiveBackdrop.app"
NATIVE="$OUT/native"
BUNDLE="$ROOT/native/mac/Bundle"

rm -rf "$OUT"
mkdir -p "$NATIVE"

echo "== Native code (Swift)"
swiftc -O -target "$TARGET" -emit-library -module-name LiveBackdropMac \
  -Xlinker -install_name -Xlinker @rpath/libLiveBackdropMac.dylib \
  "$ROOT"/native/mac/Bridge/*.swift -o "$NATIVE/libLiveBackdropMac.dylib"
swiftc -O -target "$TARGET" -module-name CameraExtension \
  "$ROOT"/native/mac/CameraExtension/*.swift -o "$NATIVE/$EXT_ID"

echo "== App (.NET)"
dotnet publish "$ROOT/src/LiveBackdrop.Mac/LiveBackdrop.Mac.csproj" -c Release -r osx-arm64 --self-contained \
  -p:Version="$VERSION" -o "$OUT/publish" -v q

echo "== Bundle"
mkdir -p "$APP/Contents/MacOS" "$APP/Contents/Resources" "$APP/Contents/Library/SystemExtensions"
cp -R "$OUT/publish/." "$APP/Contents/MacOS/"
cp "$NATIVE/libLiveBackdropMac.dylib" "$APP/Contents/MacOS/"
for tool in ffmpeg go2rtc gwell-proxy; do
  if [[ -f "$ROOT/redist-mac/$tool" ]]; then cp "$ROOT/redist-mac/$tool" "$APP/Contents/MacOS/"; else echo "warning: redist-mac/$tool missing (scripts/fetch-redist-mac.sh)"; fi
done
fill() { sed -e "s|__APP_ID__|$APP_ID|g" -e "s|__EXT_ID__|$EXT_ID|g" -e "s|__VERSION__|$VERSION|g" -e "s|__GROUP__|$GROUP|g" "$1"; }
fill "$BUNDLE/App-Info.plist" > "$APP/Contents/Info.plist"
"$ROOT/scripts/make-icon.sh" "$APP/Contents/Resources/AppIcon.icns"
cp "$BUNDLE/AppIcon.png" "$APP/Contents/Resources/AppIcon.png"   # for the camera approval guide

EXT="$APP/Contents/Library/SystemExtensions/$EXT_ID.systemextension"
mkdir -p "$EXT/Contents/MacOS"
fill "$BUNDLE/Extension-Info.plist" > "$EXT/Contents/Info.plist"
cp "$NATIVE/$EXT_ID" "$EXT/Contents/MacOS/"

echo "== Sign"
IDENTITY="${MAC_SIGN_IDENTITY:--}"
SIGN=(codesign --force --options runtime)
[[ "$IDENTITY" != "-" ]] && SIGN+=(--timestamp)
SYSEXT=""
if [[ -n "${MAC_APP_PROFILE:-}" ]]; then
  cp "$MAC_APP_PROFILE" "$APP/Contents/embedded.provisionprofile"
  # Installing a system extension is a restricted entitlement: only with a profile that grants it.
  SYSEXT="<key>com.apple.developer.system-extension.install</key><true/><key>com.apple.developer.team-identifier</key><string>$TEAM</string><key>com.apple.application-identifier</key><string>$TEAM.$APP_ID</string>"
fi
[[ -n "${MAC_EXT_PROFILE:-}" ]] && cp "$MAC_EXT_PROFILE" "$EXT/Contents/embedded.provisionprofile"
sed "s|__SYSEXT__|$SYSEXT|" "$BUNDLE/App.entitlements" > "$OUT/app.entitlements"
# Helpers (ffmpeg, go2rtc, gwell-proxy, createdump) and libraries: the same keys minus the restricted
# ones. Only the app's profile allows those, so macOS kills any other program that claims
# them (exit 137). ffmpeg still opens cameras itself, so it keeps the camera key.
sed "s|__SYSEXT__||" "$BUNDLE/App.entitlements" > "$OUT/helper.entitlements"
fill "$BUNDLE/Extension.entitlements" > "$OUT/extension.entitlements"

# Inside out: every file in MacOS (the .NET files too), the camera, then the app.
# (Not the main executable: codesign treats that as the whole bundle; it's signed with the app.)
find "$APP/Contents/MacOS" -type f ! -path "$APP/Contents/MacOS/LiveBackdrop" | while read -r f; do
  "${SIGN[@]}" --entitlements "$OUT/helper.entitlements" --sign "$IDENTITY" "$f" >/dev/null
done
"${SIGN[@]}" --entitlements "$OUT/extension.entitlements" --sign "$IDENTITY" "$EXT"
"${SIGN[@]}" --entitlements "$OUT/app.entitlements" --sign "$IDENTITY" "$APP"
codesign --verify --deep --strict "$APP" && echo "signature ok ($IDENTITY)"

ZIP="$ROOT/artifacts/LiveBackdrop-v$VERSION-osx-arm64.zip"
mkdir -p "$ROOT/artifacts"
rm -f "$ZIP"
ditto -c -k --keepParent "$APP" "$ZIP"

if [[ "$IDENTITY" != "-" && -n "${NOTARY_KEY_PATH:-}" ]]; then
  echo "== Notarise"
  xcrun notarytool submit "$ZIP" --key "$NOTARY_KEY_PATH" --key-id "$NOTARY_KEY_ID" --issuer "$NOTARY_ISSUER" --wait
  xcrun stapler staple "$APP"
  rm -f "$ZIP"
  ditto -c -k --keepParent "$APP" "$ZIP"
fi

(cd "$(dirname "$ZIP")" && shasum -a 256 "$(basename "$ZIP")" > "$(basename "$ZIP").sha256")
echo "Built $ZIP"
