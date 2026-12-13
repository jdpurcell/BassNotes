#!/usr/bin/env bash
set -euo pipefail
cd -- "$(dirname -- "${BASH_SOURCE[0]}")/.."

case "$(uname -m)" in
    arm64) rid=osx-arm64 ;;
    x86_64) rid=osx-x64 ;;
    *) echo "Unsupported macOS architecture." >&2; exit 1 ;;
esac

identity="${APPLE_DEVID_APP_CERT_NAME:-}"
if [[ -n "$identity" ]]; then
    : "${APPLE_ID_USER:?Set APPLE_ID_USER for notarization.}"
    : "${APPLE_ID_PASS:?Set APPLE_ID_PASS to an Apple app-specific password.}"
fi

version=$(dotnet msbuild BassNotes.csproj -nologo -getProperty:Version)
dotnet publish BassNotes.csproj -c Release -r "$rid" -p:DebugType=None -p:DebugSymbols=false -p:StripSymbols=true

work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
app="$work/BassNotes.app"
mkdir -p "$app/Contents/MacOS" "$app/Contents/Resources" dist
cp -R "bin/Release/net10.0/$rid/publish/." "$app/Contents/MacOS/"
rm -rf "$app/Contents/MacOS/"*.dSYM
cp assets/macos/Info.plist "$app/Contents/Info.plist"
cp assets/macos/AppIcon.icns "$app/Contents/Resources/AppIcon.icns"
/usr/libexec/PlistBuddy -c "Set :CFBundleShortVersionString $version" "$app/Contents/Info.plist"
/usr/libexec/PlistBuddy -c "Set :CFBundleVersion $version" "$app/Contents/Info.plist"
app_id=$(/usr/libexec/PlistBuddy -c "Print :CFBundleIdentifier" "$app/Contents/Info.plist")

if [[ -n "$identity" ]]; then
    echo "Signing app bundle"
    codesign --force --sign "$identity" --options runtime --timestamp "$app"
    codesign --verify --deep --strict "$app"

    team_id=$(codesign -dv --verbose=2 "$app" 2>&1 | sed -n 's/^TeamIdentifier=//p')
    if [[ -z "$team_id" || "$team_id" == "not set" ]]; then
        echo "Cannot read the Apple team ID from the signed app." >&2
        exit 1
    fi
    notary_args=(--apple-id "$APPLE_ID_USER" --password "$APPLE_ID_PASS" --team-id "$team_id")

    echo "Notarizing app bundle"
    ditto -c -k --keepParent "$app" "$work/notarization.zip"
    xcrun notarytool submit "$work/notarization.zip" "${notary_args[@]}" --wait
    xcrun stapler staple "$app"
    xcrun stapler validate "$app"
else
    codesign --force --deep --sign - "$app"
    codesign --verify --deep --strict "$app"
fi

echo "Creating disk image"
staging="$work/staging"
mkdir -p "$staging"
ditto "$app" "$staging/BassNotes.app"
ln -s /Applications "$staging/Applications"

dmg="dist/BassNotes-$version-macOS-${rid#osx-}.dmg"
rm -f "$dmg"
hdiutil create -srcfolder "$staging" -volname BassNotes -format UDSB "$work/temp.sparsebundle"
hdiutil convert "$work/temp.sparsebundle" -format ULFO -o "$dmg"

if [[ -n "$identity" ]]; then
    echo "Signing disk image"
    codesign --sign "$identity" --timestamp --identifier "$app_id.dmg" "$dmg"

    echo "Notarizing disk image"
    xcrun notarytool submit "$dmg" "${notary_args[@]}" --wait
    xcrun stapler staple "$dmg"
    xcrun stapler validate "$dmg"
    codesign --verify --strict "$dmg"
fi

printf 'Created %s\n' "$dmg"
