# Releasing Veyra

Veyra uses semantic versions and tags releases as `v<major>.<minor>.<patch>`.

## Version locations

Keep these in sync before a release:

- `src/Veyra.Cli/Program.cs` (`Version`)
- `src/Veyra.LanguageServer/Program.cs` (`Veyra Language Server <version>`)
- `editors/vscode/package.json` and `editors/vscode/package-lock.json`
- `docs/releases/v<version>.md` (release notes)

The release script checks that the CLI, language server and extension versions match.

## Local packaging

```bash
bash scripts/package-release.sh --version 1.0.0 --output release/v1.0.0
```

The script produces:

- self-contained single-file CLI archives for `win-x64`, `win-arm64`, `linux-x64`,
  `linux-arm64`, `osx-x64` and `osx-arm64`;
- `veyra-language-<version>.vsix` with bundled language servers for all six runtimes;
- `SHA256SUMS.txt`.

Requirements: .NET SDK 10.0, Node.js/npm, `zip`, `tar` and `sha256sum`.

## Automated GitHub release

`.github/workflows/release.yml` runs when a tag matching `v*` is pushed. It validates the tag
against the source versions and release notes, runs the test suite, builds all release
artifacts, writes checksums and creates a GitHub release with `gh release create`. The
workflow never overwrites an existing release.

To publish a release:

```bash
git tag -a v1.0.0 -m "Veyra 1.0.0"
git push origin v1.0.0
```

The workflow requires the default `GITHUB_TOKEN` with `contents: write` permission and a
checked-in `docs/releases/v1.0.0.md`.
