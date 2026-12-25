#!/usr/bin/env bash
# Builds OddExplorer for Linux or macOS and makes what people download, and the files automatic updates use.
#
#   scripts/pack.sh linux-x64|linux-arm64|osx-arm64|osx-x64 [folder for the result]
#
# Linux packages can be made on every system, those for macOS only on a Mac. Needs the .NET SDK, Rust (for another
# system than this one also "rustup target add" with its name and a linker for it) and
# "dotnet tool install -g vpk --version 0.0.1298".
#
# Without a certificate a Mac asks people to allow OddExplorer in System Settings. To sign, set MAC_SIGN_APP to the name of
# the "Developer ID Application" certificate and MAC_NOTARY_PROFILE to a notarytool profile, and MAC_KEYCHAIN when they
# are not in the usual keychain.
set -euo pipefail

rid=${1:?which system: linux-x64, linux-arm64, osx-arm64 or osx-x64}
cd "$(dirname "$0")/.."
out=${2:-artifacts/$rid}
work=artifacts/build-$rid
version=$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' Directory.Build.props | head -1)
processor=${rid#*-}

rm -rf "$work"
mkdir -p "$out"
dotnet publish src/OddExplorer.Desktop -c Release -r "$rid" --self-contained -o "$work/publish"
# The command, in a folder of its own beside the app. Both use the same .NET, so it only adds itself.
dotnet publish src/OddExplorer.Cli -c Release -r "$rid" --self-contained -o "$work/publish"
[ -f "$work/publish/command/oddexplorer" ] || { echo "The command is not in the package." >&2; exit 1; }
chmod +x "$work/publish/command/oddexplorer"
# The Rust side of the search. Without it the command would still work, the other way in C#, and nobody would notice.
ls "$work/publish"/libodd_engine.* > /dev/null 2>&1 || { echo "The library of the search is not in the package." >&2; exit 1; }

options=(--packId JasperDevs.OddExplorer --packVersion "$version" --packTitle OddExplorer --packAuthors jasperdevs --mainExe OddExplorer
    --channel "$rid" --runtime "$rid" --releaseNotes CHANGELOG.md --outputDir "$out")

case $rid in
linux-*)
    vpk '[linux]' pack "${options[@]}" --packDir "$work/publish" --icon src/OddExplorer/Assets/oddexplorer.png --categories 'Utility;FileTools'
    mv "$out"/*.AppImage "$out/App-OddExplorer-Linux-$processor.AppImage"
    ;;
osx-*)
    app=$work/OddExplorer.app
    mkdir -p "$app/Contents/MacOS" "$app/Contents/Resources"
    cp -R "$work/publish/." "$app/Contents/MacOS/"
    # macOS gives its newest look, Liquid Glass, only to programs that say they were made for it. This number is where
    # it looks, and the one of .NET is older. The first number is the oldest macOS that OddExplorer starts on.
    vtool -set-build-version macos 12.0 26.0 -replace -output "$app/Contents/MacOS/OddExplorer" "$app/Contents/MacOS/OddExplorer"
    cp assets/logo/oddexplorer.icns "$app/Contents/Resources/"
    sed "s/@VERSION@/$version/" scripts/Info.plist > "$app/Contents/Info.plist"
    # "-" signs without a certificate, so that the program runs under the same rules everywhere.
    options+=(--noInst --signAppIdentity "${MAC_SIGN_APP:--}" --signEntitlements scripts/OddExplorer.entitlements)
    [ -z "${MAC_NOTARY_PROFILE:-}" ] || options+=(--notaryProfile "$MAC_NOTARY_PROFILE")
    [ -z "${MAC_KEYCHAIN:-}" ] || options+=(--keychain "$MAC_KEYCHAIN")
    vpk pack "${options[@]}" --packDir "$app"

    # The download: a disk image with OddExplorer and the Applications folder to drag it to.
    image=$out/App-OddExplorer-Mac-$processor.dmg
    mkdir "$work/image"
    ditto -x -k "$out"/*-Portable.zip "$work/image"
    rm "$out"/*-Portable.zip
    ln -s /Applications "$work/image/Applications"
    hdiutil create -volname OddExplorer -srcfolder "$work/image" -fs HFS+ -format ULFO -ov "$image"
    if [ -n "${MAC_SIGN_APP:-}" ]; then
        codesign --sign "$MAC_SIGN_APP" --timestamp ${MAC_KEYCHAIN:+--keychain "$MAC_KEYCHAIN"} "$image"
    fi
    if [ -n "${MAC_NOTARY_PROFILE:-}" ]; then
        xcrun notarytool submit "$image" --wait --keychain-profile "$MAC_NOTARY_PROFILE" ${MAC_KEYCHAIN:+--keychain "$MAC_KEYCHAIN"}
        xcrun stapler staple "$image"
        spctl --assess --type open --context context:primary-signature --verbose "$image"
    fi
    ;;
*)
    echo "OddExplorer has no package for $rid here." >&2
    exit 1
    ;;
esac

# The names of the downloads stay the same in every release, so that links to the newest one work.
full=OddExplorer-Update-$version-$rid-full.nupkg
before=$(basename "$(ls "$out"/*-full.nupkg | grep -F -- "$version" | head -1)")
if [ "$before" != "$full" ]; then
    mv "$out/$before" "$out/$full"
    sed -i.bak "s/$before/$full/g" "$out/releases.$rid.json"
    rm "$out/releases.$rid.json.bak"
fi
ls -l "$out"
