#!/bin/bash
# Builds mac/build/EddaMarkdown.app for this Mac, with an ad hoc signature.
# ARCHS="arm64 x86_64" builds it for all Macs, and needs both Rust targets.
set -euo pipefail
cd "$(dirname "$0")"
export MACOSX_DEPLOYMENT_TARGET=14.0
version=$(sed -n 's/^version = "\(.*\)"/\1/p' ../Cargo.toml)

libraries=()
options=(-c release)
for arch in ${ARCHS:-$(uname -m)}; do
  target=${arch/arm64/aarch64}-apple-darwin
  cargo build --release --locked --manifest-path ../Cargo.toml --target-dir ../target/mac --target "$target"
  libraries+=("../target/mac/$target/release/libedda_core.a")
  options+=(--arch "$arch")
done
lipo -create "${libraries[@]}" -output ../target/mac/libedda_core.a
swift build "${options[@]}"
products=$(swift build "${options[@]}" --show-bin-path)

app=build/EddaMarkdown.app
if [[ -e "$app" ]]; then /usr/bin/trash "$app"; fi
mkdir -p "$app/Contents/MacOS" "$app/Contents/Resources" "$app/Contents/Frameworks"
cp "$products/EddaMarkdown" "$app/Contents/MacOS/"
strip -x "$app/Contents/MacOS/EddaMarkdown"
sed "s/VERSION/$version/" Info.plist > "$app/Contents/Info.plist"
cp ../LICENSE ../THIRD_PARTY_NOTICES.txt ../assets/AppIcon.icns "$app/Contents/Resources/"

# Only sandboxed apps need Sparkle's XPC services, and only developers its headers.
sparkle="$app/Contents/Frameworks/Sparkle.framework"
rsync -a --exclude XPCServices --exclude Headers --exclude PrivateHeaders --exclude Modules \
  .build/artifacts/sparkle/Sparkle/Sparkle.xcframework/macos-arm64_x86_64/Sparkle.framework "$app/Contents/Frameworks/"
for part in "$sparkle/Versions/B/Autoupdate" "$sparkle/Versions/B/Updater.app" "$sparkle" "$app"; do
  codesign --force --sign - "$part"
done
echo "Built $PWD/$app"
