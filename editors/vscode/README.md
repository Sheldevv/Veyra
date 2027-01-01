# Veyra Language for Visual Studio Code

Language support for the [Veyra](../../README.md) programming language.

## Installation

Download `veyra-language-1.2.0.vsix` from the Veyra GitHub release and install it:

```bash
code --install-extension veyra-language-1.2.0.vsix
```

The release `.vsix` bundles one shared, framework-dependent Veyra language server
(`server/veyra.dll`) that works on Windows, Linux and macOS across x64 and ARM64. It needs the
.NET 10 runtime (or newer) installed on the machine; no local Veyra checkout or .NET SDK is
needed. The extension detects the runtime automatically and shows an actionable message with
a download link if it is missing or too old.

For CLI commands such as **Veyra: Run Project**, install the `veyra` CLI and put it on `PATH`,
or set `veyra.cli.path` to the CLI executable. The CLI release archive includes a
self-contained `veyra` / `veyra.exe`.

## Quick start

1. Create a project in a terminal with `veyra new MyGame` and open the `MyGame` folder in
   VS Code.
2. Open `src/main.vey`. Diagnostics, completion, hover and formatting start automatically.
3. Run **Veyra: Run Project** from the Command Palette, or use the build tasks written by
   `veyra setup vscode`.
4. Press `F5` or run `veyra run` to test the program.

## Features

- `.vey` language association and syntax highlighting for keywords, declarations, types,
  comments, strings (including backtick interpolation and triple-quoted multiline strings),
  numbers and operators.
- Comment toggling (`//` and `/* */`), bracket matching, auto-closing brackets and quotes,
  indentation rules and snippets for functions, classes, structs, enums, namespaces, `match`,
  loops, `try`/`catch` and `Assets` usage.
- Language Server Protocol support:
  - live diagnostics from the Veyra compiler frontend,
  - context-aware completion (locals, parameters, members, static members, enum variants,
    keywords, std functions and restored NuGet package APIs),
  - hover with signatures and types (including XML documentation from NuGet packages),
  - package-aware workspace refresh after `veyra restore`, `veyra.toml` edits or lock changes,
  - go to definition and find references across project files,
  - semantic rename, signature help and document symbols,
  - document formatting that uses the same formatter as `veyra format`,
  - semantic tokens for semantic highlighting.
- Commands:
  - **Veyra: Run Project** (`veyra run`)
  - **Veyra: Build Debug** (`veyra build`)
  - **Veyra: Build Release** (`veyra build --release`)
  - **Veyra: Check Project** (`veyra check`)
  - **Veyra: Format Document**
  - **Veyra: Restart Language Server**
  - **Veyra: Show Generated C#** (`veyra transpile`)

## Settings

| Setting | Default | Description |
| --- | --- | --- |
| `veyra.server.path` | `""` | Path to a custom language server: a `veyra.dll` or `Veyra.LanguageServer.dll` (run with `dotnet`) or a native executable. Leave empty to use the bundled server. |
| `veyra.dotnet.path` | `""` | Path to a .NET 10+ `dotnet` executable when using the bundled or a DLL language server, or a CLI DLL. |
| `veyra.cli.path` | `""` | Path to the Veyra CLI executable or `veyra.dll`. Leave empty to use `veyra` from `PATH`. |
| `veyra.trace.server` | `"off"` | LSP message tracing (`off`, `messages`, `verbose`). |

The language server also comes from `veyra.server.path`, the bundled `server/veyra.dll`
inside the extension (launched as `dotnet server/veyra.dll lsp --stdio`), a `server/` folder
next to the extension, legacy `server/<runtime>/veyra-lsp(.exe)` binaries, or a development
checkout when one is open. The extension requires `Microsoft.NETCore.App` 10 or newer and
does not fall back to an incompatible server. If the server stops unexpectedly, the extension
restarts it up to five times and reports details in the **Veyra** output channel.

## Build and package from source

```bash
cd editors/vscode
npm ci
npm run compile
npm run package        # produces veyra-language-1.2.0.vsix from the current workspace
code --install-extension veyra-language-1.2.0.vsix
```

To produce the release `.vsix` with the shared framework-dependent language server, run
`bash scripts/package-release.sh --version 1.2.0` from the repository root. A local unpacked
build can also find a development checkout automatically.

## Troubleshooting

- **Language server not found or fails to start** — install the release `.vsix` (which includes
  the shared framework-dependent server), or set `veyra.server.path` to a built
  `veyra.dll`/`Veyra.LanguageServer.dll` and set `veyra.dotnet.path`. Check the **Veyra**
  output channel for the selected server path.
- **.NET 10 runtime missing or too old** — install the .NET 10 runtime (or newer) from
  <https://dotnet.microsoft.com/download/dotnet/10.0>, or set `veyra.dotnet.path` to a .NET
  10+ `dotnet` executable. Verify with `dotnet --list-runtimes`; the list must include
  `Microsoft.NETCore.App 10.` or a newer major version. The extension reports the runtime it
  found and does not use an incompatible server.
- **CLI commands fail** — put `veyra` on `PATH` or set `veyra.cli.path`. The CLI is in the
  platform archive from the release page.
- **No diagnostics for a project** — make sure the folder has a `veyra.toml` and that `.vey`
  files are under `[build] sources`. Open files are analyzed even without a project.
- **NuGet package APIs missing from completion/hover** — check that the package is declared
  in `veyra.toml`, that `veyra restore` succeeds, and that the package has a compatible
  target-framework asset. The language server restores missing packages on open, reads
  restored compile assets from `obj/project.assets.json`, and refreshes automatically after
  manifest, lock, `obj/project.assets.json` or restored package changes; check the **Veyra**
  output channel for `[veyra-lsp]` lines and diagnostics `VEY5401`–`VEY5406`.
  The extension enables automatic suggestions for Veyra files, so completion opens while you
  type identifiers and after `.`/`:` trigger characters; Tab and Enter accept the selected
  item. The output channel also logs the extension version/path, the selected server path and its
  SHA-256 hash, workspace root, manifest/lock/assets paths, target framework, package folders,
  restore status/reference source, reference count, resolved assembly paths (for example
  `Raylib-cs.dll`), which assemblies were loaded into the metadata resolver, namespaces
  indexed from each package assembly, and whether the `Raylib_cs` namespace was discovered in
  metadata. On Windows, encoded-drive file URIs from VS Code (`file:///c%3A/...`) are
  normalized so project files and project-local package folders are found.
- **Old Veyra 1.1.0 extension still shows the same errors after downloading the updated
  VSIX** — VS Code keeps an already-installed extension until it is replaced. Uninstall
  `veyra.veyra-language`, reload VS Code, and install the new VSIX, or run
  `code --install-extension veyra-language-1.2.0.vsix --force` and reload. The new extension
  only launches its bundled `server/veyra.dll`; it does not scan parent `Veyra.sln` folders
  for development binaries. If `veyra.server.path` or `VEYRA_SERVER_PATH` is set, confirm that
  it points to the intended server, or clear it to use the bundled one. Compare the
  `[server] bundled ... sha256=` line with the server file you built to verify the update.
- **Raylib-cs IntelliSense** — use `import Raylib_cs` or `using Raylib_cs` for unqualified
  APIs, or qualify names such as `Raylib.InitWindow(...)` and `Raylib_cs.Color.White`.
  `Color.`, `player.`, `Raylib.` and `Raylib_cs.Raylib.` provide completion after restore.
- **Missing .NET SDK when running or publishing** — install the .NET SDK 10.0 or run
  `veyra dotnet install`. The CLI binary itself does not need .NET.
- **Assets not found in the editor or program** — add `[assets]` to `veyra.toml`, check the
  paths, and rebuild. See the main README for the asset configuration and `Assets` API.
