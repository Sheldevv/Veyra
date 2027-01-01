#!/usr/bin/env bash
# Builds the official Veyra website, including the WebAssembly Playground engine.
# Requires: .NET SDK 10 with the wasm-tools workload, Node.js/npm.
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
DOTNET="${DOTNET:-dotnet}"
if [[ -n "${DOTNET_ROOT:-}" && -x "$DOTNET_ROOT/dotnet" ]]; then DOTNET="$DOTNET_ROOT/dotnet"; fi

ENGINE_DIR="$ROOT/website/.engine"
echo "==> Publishing the Veyra Playground WebAssembly engine"
"$DOTNET" publish "$ROOT/src/Veyra.Playground/Veyra.Playground.csproj" -c Release -o "$ENGINE_DIR" --nologo -v quiet

cd "$ROOT/website"
if [[ ! -d node_modules ]]; then
  echo "==> Installing website dependencies"
  npm ci --no-audit --no-fund
fi

echo "==> Building website pages and editor bundle"
VEYRA_ENGINE_DIR="$ENGINE_DIR/wwwroot" npm run build --silent
echo "==> Website output: $ROOT/website/dist"
