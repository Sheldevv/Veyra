# Releasing Veyra

Veyra uses semantic versions and tags releases as `v<major>.<minor>.<patch>`.

## Version locations

Keep these in sync before a release:

- `src/Veyra.Cli/Program.cs` (`Version`)
- `src/Veyra.Cli/CompilationCache.cs` (`CompilerVersion`)
- `src/Veyra.CodeGen/CSharpCompilerService.cs` (generated dependency metadata version)
- `src/Veyra.Cli/Veyra.Cli.csproj`, `src/Veyra.Runtime/Veyra.Runtime.csproj`,
  `src/Veyra.LanguageServer/Veyra.LanguageServer.csproj` (`Version`)
- `editors/vscode/package.json` and `editors/vscode/package-lock.json` (root package version)
- `editors/zed/extension.toml` and `editors/zed/Cargo.toml`
- `docs/releases/v<version>.md` (release notes)
- `docs/PLAYGROUND.md` (engine version text) and website content/version labels

The language server (both `veyra lsp` and `Veyra.LanguageServer`) reads
`Veyra.Cli.Program.Version`; the release script checks that the CLI, language server source,
Zed extension, VS Code extension and release notes versions match. Generated browser
application metadata (`deps.json` in `src/Veyra.CodeGen/CSharpCompilerService.cs`) uses the
same 1.2.0 version, and the Playground build embeds the same source.

## Local packaging

```bash
bash scripts/package-release.sh --version 1.2.0 --output release/v1.2.0
```

The script produces:

- self-contained single-file CLI archives for `win-x64`, `win-arm64`, `linux-x64`,
  `linux-arm64`, `osx-x64` and `osx-arm64`;
- `veyra-language-<version>.vsix` with one shared framework-dependent language server for all six runtimes (requires .NET 10+);
- `SHA256SUMS.txt`.

Requirements: .NET SDK 10.0, Node.js/npm, `zip`, `tar` and `sha256sum`. The website is built
separately with `bash scripts/build-website.sh` (needs the .NET `wasm-tools` workload and npm).

## Automated GitHub release

`.github/workflows/release.yml` runs when a tag matching `v*` is pushed. It validates the tag
against the source versions and release notes, runs the test suite, builds all release
artifacts, writes checksums and creates a GitHub release with `gh release create`. The
workflow never overwrites an existing release.

To publish a release:

```bash
git tag -a v1.2.0 -m "Veyra 1.2.0"
git push origin v1.2.0
```

The workflow requires the default `GITHUB_TOKEN` with `contents: write` permission and a
checked-in `docs/releases/v1.2.0.md`.
