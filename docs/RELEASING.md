# Releasing Veyra

Veyra uses semantic versions and tags releases as `v<major>.<minor>.<patch>`.

## Version locations

Keep these in sync before a release:

- `src/Veyra.Cli/Program.cs` (`Version`)
- `src/Veyra.Cli/CompilationCache.cs` (`CompilerVersion`)
- `src/Veyra.CodeGen/CSharpCompilerService.cs` (generated dependency metadata version)
- `src/Veyra.Cli/Veyra.Cli.csproj`, `src/Veyra.Runtime/Veyra.Runtime.csproj`,
  `src/Veyra.LanguageServer/Veyra.LanguageServer.csproj` (`Version`)
- `editors/vscode/package.json` and `editors/vscode/package-lock.json`
- `editors/zed/extension.toml`
- `docs/releases/v<version>.md` (release notes)

The language server (both `veyra lsp` and `Veyra.LanguageServer`) reads
`Veyra.Cli.Program.Version`; the release script checks that the CLI, language server source,
Zed extension, VS Code extension and release notes versions match.

## Local packaging

```bash
bash scripts/package-release.sh --version 1.1.0 --output release/v1.1.0
```

The script produces:

- self-contained single-file CLI archives for `win-x64`, `win-arm64`, `linux-x64`,
  `linux-arm64`, `osx-x64` and `osx-arm64`;
- `veyra-language-<version>.vsix` with one shared framework-dependent language server for all six runtimes (requires .NET 10+);
- `SHA256SUMS.txt`.

Requirements: .NET SDK 10.0, Node.js/npm, `zip`, `tar` and `sha256sum`.

## Automated GitHub release

`.github/workflows/release.yml` runs when a tag matching `v*` is pushed. It validates the tag
against the source versions and release notes, runs the test suite, builds all release
artifacts, writes checksums and creates a GitHub release with `gh release create`. The
workflow never overwrites an existing release.

To publish a release:

```bash
git tag -a v1.1.0 -m "Veyra 1.1.0"
git push origin v1.1.0
```

The workflow requires the default `GITHUB_TOKEN` with `contents: write` permission and a
checked-in `docs/releases/v1.1.0.md`.
