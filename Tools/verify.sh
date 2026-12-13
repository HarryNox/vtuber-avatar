#!/bin/bash
# Runs the built app headless (-batchmode) against recorded inputs and writes logs/frames.
# Usage: Tools/verify.sh <test-name> <out-dir> [app options...]
set -uo pipefail
cd "$(dirname "$0")/.."
APP="${APP:-Build/VTuberAvatar.app}"
BIN="$APP/Contents/MacOS/$(/usr/bin/plutil -extract CFBundleExecutable raw "$APP/Contents/Info.plist")"
name="$1"; out="$2"; shift 2
case "$name" in ''|*[!A-Za-z0-9_.-]*) echo "verify: invalid test name '$name'" >&2; exit 2;; esac
case "$out" in /*) ;; *) echo "verify: output folder must be an absolute path: '$out'" >&2; exit 2;; esac
case "$out/" in "$PWD"/*) echo "verify: output folder must be outside the project: '$out'" >&2; exit 2;; esac
rm -rf "$out"; mkdir -p "$out"
[ -n "${VT_SETTINGS:-}" ] && cp "$VT_SETTINGS" "$out/settings.json"
"$BIN" -batchmode -vtTest -vtOut "$out" -vtSettings "$out/settings.json" -logFile "$out/player.log" "$@"
code=$?
echo "[$name] exit=$code"
tail -n 3 "$out/test.log" 2>/dev/null
exit $code
