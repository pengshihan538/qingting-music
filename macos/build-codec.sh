#!/bin/bash
set -euo pipefail

output="$1"
mkdir -p "$output"
output="$(cd "$output" && pwd)"
scratch="$(mktemp -d)"
trap 'rm -rf "$scratch"' EXIT

ffmpeg_version=8.1.2
lame_version=3.100
ffmpeg_archive="ffmpeg-$ffmpeg_version.tar.xz"
lame_archive="lame_${lame_version}.orig.tar.gz"
download() {
  local url="$1" filename="$2" checksum="$3"
  curl --fail --location --retry 4 --retry-delay 2 --output "$scratch/$filename" "$url"
  (cd "$scratch"; printf '%s  %s\n' "$checksum" "$filename" | shasum -a 256 --check)
}
download "https://ffmpeg.org/releases/$ffmpeg_archive" "$ffmpeg_archive" \
  464beb5e7bf0c311e68b45ae2f04e9cc2af88851abb4082231742a74d97b524c
download "https://deb.debian.org/debian/pool/main/l/lame/$lame_archive" "$lame_archive" \
  ddfe36cab873794038ae2c1210557ad34857a4b6bdc515785d1da9e175b1da1e
prefix="$scratch/prefix"
export MACOSX_DEPLOYMENT_TARGET=13.0
export CC=clang
jobs="$(sysctl -n hw.logicalcpu)"
autoconf_cpu="$(uname -m)"
[[ "$autoconf_cpu" != arm64 ]] || autoconf_cpu=aarch64

cd "$scratch"
tar -xf "$lame_archive"
cd "lame-$lame_version"
# This obsolete entry is declared in the old export list but never defined.
sed -i '' '/^lame_init_old$/d' include/libmp3lame.sym
CFLAGS="-O2 -Wno-implicit-function-declaration" ./configure --prefix="$prefix" \
  --build="$autoconf_cpu-apple-darwin" --host="$autoconf_cpu-apple-darwin" \
  --enable-shared --disable-static --disable-frontend --disable-gtktest --disable-nasm
make -j"$jobs" install
install_name_tool -id @rpath/libmp3lame.0.dylib "$prefix/lib/libmp3lame.0.dylib"

cd "$scratch"
tar -xf "$ffmpeg_archive"
cd "ffmpeg-$ffmpeg_version"
./configure --prefix="$prefix" --cc=clang \
  --disable-autodetect --disable-doc --disable-debug --disable-network --disable-x86asm \
  --disable-avdevice --disable-ffplay --disable-static --enable-shared --install-name-dir=@rpath \
  --enable-libmp3lame --enable-zlib --extra-cflags="-I$prefix/include" \
  --extra-ldflags="-L$prefix/lib -Wl,-rpath,@executable_path" \
  --disable-encoders --enable-encoder=libmp3lame,mjpeg,pcm_s16le,wrapped_avframe,png \
  --disable-muxers --enable-muxer=mp3,wav,null,image2
make -j"$jobs" install

mkdir -p "$output/Notices" "$output/Upstream"
cp "$prefix/bin/ffmpeg" "$prefix/bin/ffprobe" "$output/"
for library in "$prefix"/lib/*.*.dylib; do
  [[ -f "$library" ]] || continue
  name="$(basename "$library")"
  if [[ "$name" =~ ^lib(avcodec|avformat|avutil|avfilter|swresample|swscale|mp3lame)\.[0-9]+\.dylib$ ]]; then
    cp -L "$library" "$output/$name"
  fi
done
cp "$scratch/$ffmpeg_archive" "$scratch/$lame_archive" "$output/Upstream/"
cp COPYING.LGPLv2.1 "$output/Notices/FFmpeg-LGPL-2.1.txt"
cp "$scratch/lame-$lame_version/COPYING" "$output/Notices/LAME-COPYING.txt"
cat > "$output/Notices/Codec-source.txt" <<EOF
FFmpeg $ffmpeg_version: https://ffmpeg.org/releases/$ffmpeg_archive
LAME $lame_version: https://deb.debian.org/debian/pool/main/l/lame/$lame_archive
FFmpeg and LAME are separate, dynamically linked components. Their unmodified
source tarballs and the build instructions are also offered with this release:
https://github.com/pengshihan538/qingting-music/releases/tag/v2.2.0
Build instructions: macos/build-codec.sh in the project's source repository.
EOF
for item in "$output"/ffmpeg "$output"/ffprobe "$output"/*.dylib; do
  while IFS= read -r dependency; do
    [[ "$dependency" != "$prefix/"* ]] || install_name_tool -change "$dependency" "@rpath/$(basename "$dependency")" "$item"
  done < <(otool -L "$item" | tail -n+2 | awk '{print $1}')
  if [[ "$item" == *.dylib ]]; then
    install_name_tool -id "@rpath/$(basename "$item")" "$item"
  fi
  codesign --force --sign - "$item"
done
"$output/ffmpeg" -hide_banner -version
"$output/ffprobe" -hide_banner -version
