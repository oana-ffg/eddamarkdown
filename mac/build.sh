#!/bin/bash
# Builds mac/build/EddaMarkdown.app with an ad hoc signature.
set -euo pipefail
cd "$(dirname "$0")"
export MACOSX_DEPLOYMENT_TARGET=14.0
export EDDA_CORE_DIR="$PWD/../target/mac/release"
version=$(sed -n 's/^version = "\(.*\)"/\1/p' ../Cargo.toml)

CARGO_TARGET_DIR="$PWD/../target/mac" cargo build --release --locked --manifest-path ../Cargo.toml
swift build -c release

app=build/EddaMarkdown.app
if [[ -e "$app" ]]; then /usr/bin/trash "$app"; fi
mkdir -p "$app/Contents/MacOS" "$app/Contents/Resources"
cp .build/release/EddaMarkdown "$app/Contents/MacOS/"
strip -x "$app/Contents/MacOS/EddaMarkdown"
sed "s/VERSION/$version/" Info.plist > "$app/Contents/Info.plist"
cp ../LICENSE ../THIRD_PARTY_NOTICES.txt "$app/Contents/Resources/"
codesign --force --options runtime --sign - "$app"
echo "Built $PWD/$app"
