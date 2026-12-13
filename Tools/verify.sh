#!/bin/bash
# Runs the built app headless (-batchmode) against recorded inputs and writes logs/frames.
# Usage: Tools/verify.sh <test-name> <out-dir> [app options...]
set -uo pipefail
cd "$(dirname "$0")/.."
APP="${APP:-Build/VTuberAvatar.app}"
BIN="$APP/Contents/MacOS/$(/usr/bin/plutil -extract CFBundleExecutable raw "$APP/Contents/Info.plist")"
name="$1"; out="$2"; shift 2
rm -rf "$out"; mkdir -p "$out"
[ -n "${VT_SETTINGS:-}" ] && cp "$VT_SETTINGS" "$out/settings.json"
"$BIN" -batchmode -vtTest -vtOut "$out" -vtSettings "$out/settings.json" -logFile "$out/player.log" "$@"
code=$?
echo "[$name] exit=$code"
tail -n 3 "$out/test.log" 2>/dev/null
exit $code
