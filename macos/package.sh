#!/bin/bash
set -euo pipefail

here="$(cd "$(dirname "$0")" && pwd)"
artifacts="$(cd "$1" && pwd)"
out="$2"
mkdir -p "$out"
out="$(cd "$out" && pwd)"
scratch="$(mktemp -d)"
mount="$scratch/mount"
cleanup() {
  if mount | grep -Fq "on $mount "; then hdiutil detach "$mount" >/dev/null || true; fi
  rm -rf "$scratch"
}
trap cleanup EXIT
stage="$scratch/stage"
app="$stage/轻听.app"
codec="$app/Contents/Resources/Codec"
arm="$artifacts/qingting-arm64"
intel="$artifacts/qingting-x86_64"
mkdir -p "$app/Contents/MacOS" "$codec" "$mount"
cp "$here/Info.plist" "$app/Contents/"
plutil -lint "$app/Contents/Info.plist"
iconset="$scratch/QingTing.iconset"
mkdir -p "$iconset"
for size in 16 32 128 256 512; do
  sips -z "$size" "$size" "$here/AppIcon.png" --out "$iconset/icon_${size}x${size}.png" >/dev/null
  double=$((size * 2))
  sips -z "$double" "$double" "$here/AppIcon.png" --out "$iconset/icon_${size}x${size}@2x.png" >/dev/null
done
iconutil -c icns "$iconset" -o "$app/Contents/Resources/QingTing.icns"
lipo -create "$arm/native/QingTing" "$intel/native/QingTing" -output "$app/Contents/MacOS/QingTing"
chmod +x "$app/Contents/MacOS/QingTing"
lipo "$app/Contents/MacOS/QingTing" -verify_arch arm64 x86_64
for input in "$arm/codec/ffmpeg" "$arm/codec/ffprobe" "$arm/codec/"*.dylib; do
  filename="$(basename "$input")"
  lipo -create "$input" "$intel/codec/$filename" -output "$codec/$filename"
  lipo "$codec/$filename" -verify_arch arm64 x86_64
  chmod +x "$codec/$filename"
  codesign --force --sign - "$codec/$filename"
done
cp -R "$arm/codec/Notices" "$codec/"
codesign --force --sign - "$app"
codesign --verify --strict --deep "$app"
ln -s /Applications "$stage/Applications"
cat > "$stage/安装说明.txt" <<'EOF'
轻听 2.5.0 · macOS

将「轻听」拖入「Applications」后启动。支持 macOS 13 或更新版本，以及 Apple 芯片和 Intel Mac。
转换组件已随应用附带。

连接通过 USB 挂载为磁盘的耳机或播放器，再在应用中刷新并选择设备。
同步完成后选择「安全弹出」或「继续使用」。

这是预览版，安装包尚未取得 Apple Developer ID 签名和公证。
EOF

dmg="$out/QingTing-2.5.0-macOS-universal.dmg"
hdiutil create -volname "QingTing" -srcfolder "$stage" -format UDZO -fs HFS+ -ov "$dmg"
hdiutil verify "$dmg"
hdiutil attach "$dmg" -readonly -nobrowse -mountpoint "$mount"
mounted="$mount/轻听.app"
codesign --verify --strict --deep "$mounted"
"$mounted/Contents/MacOS/QingTing" --version
codec="$mounted/Contents/Resources/Codec"
python3 - "$scratch/generated-test.wav" <<'PY'
import math
import struct
import sys
import wave

with wave.open(sys.argv[1], 'wb') as tone:
    tone.setparams((1, 2, 44100, 0, 'NONE', 'not compressed'))
    tone.writeframes(b''.join(struct.pack('<h', int(4000 * math.sin(2 * math.pi * 440 * i / 44100))) for i in range(44100)))
PY
"$codec/ffmpeg" -hide_banner -v error -i "$scratch/generated-test.wav" \
  -af volume=-24dB -c:a libmp3lame -b:a 320k "$scratch/generated-test.mp3"
"$codec/ffprobe" -v error -select_streams a:0 -show_entries stream=codec_name,bit_rate "$scratch/generated-test.mp3"
hdiutil detach "$mount"

cp "$here/build-codec.sh" "$arm/codec/Upstream/"
cp -R "$arm/codec/Notices" "$arm/codec/Upstream/"
tar -C "$arm/codec/Upstream" -czf "$out/QingTing-2.5.0-Codec-Sources.tar.gz" .
cd "$out"
shasum -a 256 QingTing-* > SHA256SUMS.txt
