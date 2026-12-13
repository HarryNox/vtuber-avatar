#!/bin/bash
# Builds Build/VTuberAvatar.app (Apple Silicon) in batch mode.
set -uo pipefail
cd "$(dirname "$0")/.."
UNITY="${UNITY:-/Applications/Unity/Hub/Editor/6000.3.18f1/Unity.app/Contents/MacOS/Unity}"
mkdir -p Logs
"$UNITY" -batchmode -quit -projectPath "$PWD" -buildTarget OSXUniversal \
  -executeMethod VTuber.Editor.ProjectBuilder.Build -logFile "$PWD/Logs/build.log"
code=$?
grep -E "error CS|warning CS|\[VTuber\]" Logs/build.log | sort -u
echo "unity exit=$code"
exit $code
