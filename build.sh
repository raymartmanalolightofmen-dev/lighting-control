#!/bin/sh
# Builds the demo with the Swift compiler directly, without Swift Package
# Manager. Use this if `swift run` fails with an "Invalid manifest" error,
# which happens when the Command Line Tools install is mismatched.
set -e
cd "$(dirname "$0")"
OUT=.build/manual
mkdir -p "$OUT"
echo "Building engine..."
swiftc -O -module-name DMXEngine -parse-as-library \
  -emit-module -emit-module-path "$OUT/DMXEngine.swiftmodule" \
  -emit-library -static -o "$OUT/libDMXEngine.a" \
  Sources/DMXEngine/*.swift
echo "Building demo..."
swiftc -O -I "$OUT" -L "$OUT" -lDMXEngine Sources/DMXDemo/main.swift -o "$OUT/dmx-demo"
echo "Done. Run it with:  $OUT/dmx-demo --universes 4"
