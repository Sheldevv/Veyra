#!/usr/bin/env bash
# Builds every downloadable Veyra 1.x release artifact:
#   - self-contained single-file CLI archives for all supported runtimes
#   - a VS Code extension (.vsix) with a shared framework-dependent language server
#   - SHA-256 checksums
# Requires: .NET SDK 10, Node.js/npm, zip, tar, sha256sum.
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
RIDS=(win-x64 win-arm64 linux-x64 linux-arm64 osx-x64 osx-arm64)
VERSION=""
OUTPUT=""

usage() {
  cat <<'EOF'
Usage: scripts/package-release.sh [--version <version>] [--output <directory>]

Options:
  --version <version>  Release version (default: read from src/Veyra.Cli/Program.cs)
  --output <directory> Output directory (default: release/v<version>)
  -h, --help           Show this help
EOF
}

while [[ $# -gt 0 ]]; do
  case "$1" in
    --version) VERSION="${2:-}"; shift 2 ;;
    --output) OUTPUT="${2:-}"; shift 2 ;;
    -h|--help) usage; exit 0 ;;
    *) echo "error: unknown argument '$1'" >&2; usage >&2; exit 2 ;;
  esac
done

CLI_VERSION="$(sed -n 's/.*public const string Version = "\([^"]*\)";.*/\1/p' "$ROOT/src/Veyra.Cli/Program.cs" | head -n 1)"
if [[ -z "$CLI_VERSION" ]]; then
  echo "error: cannot read the CLI version from src/Veyra.Cli/Program.cs" >&2
  exit 1
fi
if [[ -z "$VERSION" ]]; then VERSION="$CLI_VERSION"; fi
if [[ "$VERSION" != "$CLI_VERSION" ]]; then
  echo "error: requested release version '$VERSION' does not match the CLI version '$CLI_VERSION'." >&2
  exit 1
fi

EXT_VERSION="$(node -p "require('$ROOT/editors/vscode/package.json').version")"
if [[ "$EXT_VERSION" != "$VERSION" ]]; then
  echo "error: VS Code extension version '$EXT_VERSION' does not match the release version '$VERSION'." >&2
  exit 1
fi
if ! grep -q 'Veyra.Cli.Program.Version' "$ROOT/src/Veyra.Cli/LanguageServer/LspServer.cs"; then
  echo "error: the language server does not use the shared CLI version constant." >&2
  exit 1
fi
ZED_VERSION="$(sed -n 's/^version = "\([^"]*\)".*/\1/p' "$ROOT/editors/zed/extension.toml" | head -n 1)"
if [[ "$ZED_VERSION" != "$VERSION" ]]; then
  echo "error: Zed extension version '$ZED_VERSION' does not match the release version '$VERSION'." >&2
  exit 1
fi
if [[ ! -f "$ROOT/docs/releases/v$VERSION.md" ]]; then
  echo "error: missing release notes docs/releases/v$VERSION.md." >&2
  exit 1
fi

if [[ -z "$OUTPUT" ]]; then OUTPUT="$ROOT/release/v$VERSION"; fi
mkdir -p "$OUTPUT"
OUTPUT="$(cd "$OUTPUT" && pwd)"
TMP="$(mktemp -d)"
trap 'rm -rf "$TMP"' EXIT
rm -f "$OUTPUT"/SHA256SUMS.txt

DOTNET="${DOTNET:-dotnet}"
if [[ -n "${DOTNET_ROOT:-}" && -x "$DOTNET_ROOT/dotnet" ]]; then DOTNET="$DOTNET_ROOT/dotnet"; fi

echo "==> Packaging Veyra $VERSION into $OUTPUT"
echo "==> Building the runtime assembly shipped beside the CLI and language server"
"$DOTNET" build "$ROOT/src/Veyra.Runtime/Veyra.Runtime.csproj" -c Release -o "$TMP/runtime" --nologo -v quiet
RUNTIME_DLL="$TMP/runtime/Veyra.Runtime.dll"

# Single-file .NET apps bundle managed assemblies inside the executable. The Veyra CLI and
# language server compile user projects with Roslyn, which needs the .NET framework
# assemblies (the trusted platform assemblies) and Veyra.Runtime.dll as files on disk.
# IncludeAllContentForSelfExtract makes the host extract them so metadata and reference
# resolution work; otherwise the CLI cannot find imported .NET types such as
# System.Numerics.Vector2. Veyra.Runtime.dll also ships as a sidecar next to the executable.
echo "==> Building self-contained single-file CLI archives"
for rid in "${RIDS[@]}"; do
  stage="$TMP/cli-$rid"
  echo "    CLI $rid"
  "$DOTNET" publish "$ROOT/src/Veyra.Cli/Veyra.Cli.csproj" \
    -c Release -r "$rid" --self-contained true \
    -p:PublishSingleFile=true \
    -p:IncludeNativeLibrariesForSelfExtract=true \
    -p:IncludeAllContentForSelfExtract=true \
    -p:DebugType=none -p:DebugSymbols=false \
    -o "$stage" --nologo -v quiet
  cp "$RUNTIME_DLL" "$stage/Veyra.Runtime.dll"
  if [[ "$rid" == win-* ]]; then
    (cd "$stage" && zip -q "$OUTPUT/veyra-$VERSION-$rid.zip" veyra.exe Veyra.Runtime.dll)
  else
    (cd "$stage" && tar -czf "$OUTPUT/veyra-$VERSION-$rid.tar.gz" veyra Veyra.Runtime.dll)
  fi
done

echo "==> Building framework-dependent language server for the VS Code extension"
# The extension ships one platform-neutral framework-dependent copy of `veyra.dll` and
# launches `dotnet veyra.dll lsp --stdio` with the user's installed .NET 10+ runtime. This
# replaces six duplicated self-contained runtimes and works on Windows, Linux and macOS
# across x64 and ARM64. The extension checks the runtime version and reports an actionable
# error when it is missing or too old.
SERVER_DIR="$ROOT/editors/vscode/server"
rm -rf "$SERVER_DIR"
mkdir -p "$SERVER_DIR"
LSP_STAGE="$TMP/lsp-framework-dependent"
"$DOTNET" publish "$ROOT/src/Veyra.Cli/Veyra.Cli.csproj" \
  -c Release --no-self-contained \
  -p:UseAppHost=false \
  -p:DebugType=none -p:DebugSymbols=false \
  -o "$LSP_STAGE" --nologo -v quiet
for file in "$LSP_STAGE"/*.dll "$LSP_STAGE"/*.json; do
  [[ -f "$file" ]] || continue
  cp "$file" "$SERVER_DIR/$(basename "$file")"
done
for required in veyra.dll veyra.deps.json veyra.runtimeconfig.json Veyra.Runtime.dll Microsoft.CodeAnalysis.dll Microsoft.CodeAnalysis.CSharp.dll; do
  if [[ ! -f "$SERVER_DIR/$required" ]]; then
    echo "error: framework-dependent language server is missing $required" >&2
    exit 1
  fi
done

echo "==> Building VS Code extension"
cd "$ROOT/editors/vscode"
if [[ ! -d node_modules ]]; then
  npm ci --no-audit --no-fund
fi
npm run compile --silent
npx vsce package --allow-missing-repository --out "$OUTPUT/veyra-language-$VERSION.vsix"

echo "==> Writing checksums"
cd "$OUTPUT"
find . -maxdepth 1 -type f ! -name SHA256SUMS.txt -printf '%f\n' | sort | xargs sha256sum > SHA256SUMS.txt
echo "==> Done. Artifacts:"
ls -1 "$OUTPUT"
