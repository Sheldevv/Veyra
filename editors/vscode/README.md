# Veyra Language for Visual Studio Code

Language support for the [Veyra](../../README.md) programming language.

## Installation

Download `veyra-language-1.1.0.vsix` from the Veyra GitHub release and install it:

```bash
code --install-extension veyra-language-1.1.0.vsix
```

The release `.vsix` is self-contained. It bundles the Veyra language server for Windows x64,
Windows ARM64, Linux x64, Linux ARM64, macOS Intel and Apple Silicon, so it does not need a
local Veyra checkout or a separately installed .NET runtime for editor features.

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
    keywords and std functions),
  - hover with signatures and types,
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
| `veyra.server.path` | `""` | Path to a custom language server: a `Veyra.LanguageServer.dll` (run with `dotnet`) or a native executable. Leave empty to use the bundled server. |
| `veyra.dotnet.path` | `""` | Path to the `dotnet` executable when using a DLL language server or CLI DLL. |
| `veyra.cli.path` | `""` | Path to the Veyra CLI executable or `veyra.dll`. Leave empty to use `veyra` from `PATH`. |
| `veyra.trace.server` | `"off"` | LSP message tracing (`off`, `messages`, `verbose`). |

The language server also comes from `veyra.server.path`, a bundled `server/<runtime>/veyra-lsp`
inside the extension, a `server/` folder next to the extension, or a development checkout when
one is open. If the server stops unexpectedly, the extension restarts it up to five times and
reports details in the **Veyra** output channel.

## Build and package from source

```bash
cd editors/vscode
npm ci
npm run compile
npm run package        # produces veyra-language-1.1.0.vsix without bundled servers
code --install-extension veyra-language-1.1.0.vsix
```

To produce the release `.vsix` with bundled servers for all platforms, run
`bash scripts/package-release.sh --version 1.1.0` from the repository root.

## Troubleshooting

- **Language server not found or fails to start** — install the release `.vsix` (which includes
  bundled servers), or set `veyra.server.path` to a built `Veyra.LanguageServer.dll` and set
  `veyra.dotnet.path`. Check the **Veyra** output channel for the selected server path.
- **CLI commands fail** — put `veyra` on `PATH` or set `veyra.cli.path`. The CLI is in the
  platform archive from the release page.
- **No diagnostics for a project** — make sure the folder has a `veyra.toml` and that `.vey`
  files are under `[build] sources`. Open files are analyzed even without a project.
- **Missing .NET SDK when running or publishing** — install the .NET SDK 10.0 or run
  `veyra dotnet install`. The CLI binary itself does not need .NET.
- **Assets not found in the editor or program** — add `[assets]` to `veyra.toml`, check the
  paths, and rebuild. See the main README for the asset configuration and `Assets` API.
