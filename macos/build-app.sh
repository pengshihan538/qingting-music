#!/bin/bash
set -euo pipefail

here="$(cd "$(dirname "$0")" && pwd)"
codec="$(cd "$1" && pwd)"
output="$2"
mkdir -p "$output"
output="$(cd "$output" && pwd)"
arch="$(uname -m)"
target="$arch-apple-macos13.0"

xcrun swiftc -parse-as-library -target "$target" -O \
  "$here/Sources/Media.swift" "$here/Sources/Storage.swift" "$here/Sources/Playlists.swift" "$here/Tests/Smoke.swift" \
  -o "$output/QingTingTests"
"$output/QingTingTests" "$codec" "$here/AppIcon.png"
xcrun swiftc -parse-as-library -target "$target" -O \
  "$here/Sources/Media.swift" "$here/Sources/Storage.swift" "$here/Sources/Playlists.swift" "$here/Sources/Interface.swift" \
  -o "$output/QingTing"
