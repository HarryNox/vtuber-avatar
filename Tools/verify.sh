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
# The app occasionally hangs while quitting after the test has finished; never let that block forever.
limit="${VT_TIMEOUT:-1800}"; grace=30
prev=""; for a in "$@"; do [ "$prev" = "-vtSoakMinutes" ] && limit=$(( ${a%.*} * 60 + 600 )); prev="$a"; done
"$BIN" -batchmode -vtTest -vtOut "$out" -vtSettings "$out/settings.json" -logFile "$out/player.log" "$@" &
pid=$!; start=$SECONDS; finished=-1; note=""
trap 'kill $pid 2>/dev/null; exit 130' INT TERM HUP
while kill -0 $pid 2>/dev/null; do
  if [ $finished -lt 0 ] && grep -q "^test finished" "$out/test.log" 2>/dev/null; then finished=$SECONDS; fi
  if [ $finished -ge 0 ] && [ $((SECONDS - finished)) -ge $grace ]; then note="quit hung ${grace}s after the test finished; killed"; break; fi
  if [ $((SECONDS - start)) -ge "$limit" ]; then note="timed out after ${limit}s$([ $finished -ge 0 ] && echo " (the test had finished)"); killed"; break; fi
  sleep 1
done
if [ -n "$note" ]; then
  kill $pid 2>/dev/null; sleep 2; kill -9 $pid 2>/dev/null
  wait $pid 2>/dev/null
  if [ $finished -ge 0 ]; then code=0; else code=124; fi
  echo "[$name] WARNING: $note"
else
  wait $pid; code=$?
fi
echo "[$name] exit=$code"
tail -n 3 "$out/test.log" 2>/dev/null
exit $code
