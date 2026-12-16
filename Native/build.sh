#!/bin/bash
set -euo pipefail
cd "$(dirname "$0")"
OUT=../Assets/Plugins/macOS/VTFaceTracker.bundle
rm -rf build "$OUT"
mkdir -p build "$OUT/Contents/MacOS"
for arch in arm64 x86_64; do
  xcrun clang -isysroot "$(xcrun --sdk macosx --show-sdk-path)" -fobjc-arc -O2 -arch $arch -mmacosx-version-min=12.0 -bundle VTFaceTracker.m \
    -framework Foundation -framework AppKit -framework AVFoundation -framework Vision \
    -framework CoreVideo -framework QuartzCore -framework UniformTypeIdentifiers -framework Accelerate \
    -o build/VTFaceTracker_$arch
done
lipo -create build/VTFaceTracker_arm64 build/VTFaceTracker_x86_64 -output "$OUT/Contents/MacOS/VTFaceTracker"
cat > "$OUT/Contents/Info.plist" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>CFBundleExecutable</key><string>VTFaceTracker</string>
  <key>CFBundleIdentifier</key><string>local.vtuber.facetracker</string>
  <key>CFBundlePackageType</key><string>BNDL</string>
  <key>CFBundleName</key><string>VTFaceTracker</string>
  <key>CFBundleVersion</key><string>1.0</string>
</dict>
</plist>
PLIST
codesign --force -s - "$OUT"
echo "built $OUT"
