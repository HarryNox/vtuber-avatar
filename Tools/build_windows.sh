#!/bin/bash
# Builds Build/Windows/VTuberAvatar.exe (64 bit) on a Mac in batch mode and packs it as Build/VTuberAvatar-Windows.zip.
# Needs the "Windows Build Support (Mono)" module of the Unity editor.
set -uo pipefail
cd "$(dirname "$0")/.."
UNITY="${UNITY:-/Applications/Unity/Hub/Editor/6000.3.18f1/Unity.app/Contents/MacOS/Unity}"
OUT="Build/Windows"
mkdir -p Logs
rm -rf "$OUT"
VT_BUILD_PATH="$PWD/$OUT/VTuberAvatar.exe" "$UNITY" -batchmode -quit -projectPath "$PWD" -buildTarget Win64 \
  -executeMethod VTuber.Editor.ProjectBuilder.BuildWindows -logFile "$PWD/Logs/build_windows.log"
code=$?
grep -E "error CS|warning CS|Shader error|Shader warning|\[VTuber\]" Logs/build_windows.log | sort -u
echo "unity exit=$code"
[ $code -eq 0 ] || exit $code
# Debugging files that must not be shipped.
rm -rf "$OUT"/*_BurstDebugInformation_DoNotShip "$OUT"/*_BackUpThisFolder_ButDontShipItWithYourGame
cp LICENSE THIRD_PARTY_NOTICES.md "$OUT/" 2>/dev/null
rm -f Build/VTuberAvatar-Windows.zip
(cd "$OUT" && /usr/bin/zip -qr -X ../VTuberAvatar-Windows.zip .)
ls -la Build/VTuberAvatar-Windows.zip
