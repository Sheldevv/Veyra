# Veyra Language for Visual Studio Code

Language support for the [Veyra](../../README.md) programming language.

## Features

- `.vey` language association, syntax highlighting (keywords, declarations, types, comments, strings including backtick interpolation and triple-quoted multiline strings, numbers, operators).
- Comment toggling (`//` and `/* */`), bracket matching, auto-closing brackets and quotes, indentation rules.
- Snippets for functions, `main`, classes, structs, enums, namespaces, `match`, loops, `try`/`catch` and `print`.
- Language Server Protocol support through `Veyra.LanguageServer`:
  - live diagnostics from the real Veyra compiler frontend,
  - context-aware completion (locals, parameters, members after `self.`/`obj.`, static members after `TypeName.`, enum variants, keywords, std functions),
  - hover with signatures and types,
  - go to definition and find references across project files,
  - semantic rename, signature help, document symbols,
  - document formatting that uses the same formatter as `veyra format`,
  - semantic tokens for semantic highlighting.
- Commands:
  - **Veyra: Run Project** (`veyra run`)
  - **Veyra: Build Debug** (`veyra build`)
  - **Veyra: Build Release** (`veyra build --release`)
  - **Veyra: Check Project** (`veyra check`)
  - **Veyra: Format Document**
  - **Veyra: Restart Language Server**
  - **Veyra: Show Generated C#** (`veyra transpile -o .veyra/generated`, then opens the generated C# in an editor tab)

## Requirements

- The Veyra language server (`Veyra.LanguageServer`) and the Veyra CLI (`veyra`). In this repository both are built with `dotnet build Veyra.sln`.
- The .NET SDK 10.0 (the server runs on the installed .NET runtime).

The extension detects the server and CLI automatically:

1. from the `veyra.server.path` / `veyra.dotnet.path` / `veyra.cli.path` settings when set;
2. otherwise from the workspace or extension folder (`src/Veyra.LanguageServer/bin/{Debug,Release}/net10.0/Veyra.LanguageServer.dll` and `src/Veyra.Cli/bin/.../veyra`);
3. otherwise from a `server/` folder next to the extension;
4. otherwise from `dotnet`/`veyra` on `PATH`.

No configuration is needed for basic functionality when the repository has been built or when `veyra` is on `PATH`.

## Settings

| Setting | Default | Description |
| --- | --- | --- |
| `veyra.server.path` | `""` | Path to `Veyra.LanguageServer.dll` (run with `dotnet`) or a native server executable. |
| `veyra.dotnet.path` | `""` | Path to the `dotnet` executable. |
| `veyra.cli.path` | `""` | Path to the `veyra` CLI executable or `veyra.dll`. |
| `veyra.trace.server` | `"off"` | LSP message tracing (`off`, `messages`, `verbose`). |

If the server crashes, the extension restarts it automatically (up to five times) and reports the error in the **Veyra** output channel. Use **Veyra: Restart Language Server** to restart it manually.

## Build and package locally

```bash
cd editors/vscode
npm install
npm run compile
npm run package        # produces veyra-language-0.1.0.vsix
code --install-extension veyra-language-0.1.0.vsix
```

The extension is not published to the Visual Studio Marketplace. Install it from the local `.vsix` file.

## Troubleshooting

- **"Veyra language server not found"** — build the solution (`dotnet build Veyra.sln`) or set `veyra.server.path` to the built `Veyra.LanguageServer.dll`.
- **"You must install .NET"** — install the .NET SDK 10.0 or set `veyra.dotnet.path` to an existing `dotnet` executable.
- **No diagnostics for a project** — make sure the project has a `veyra.toml` and that the `.vey` files are under the configured `[build] sources` directories. Open files are always analyzed even without a project.
- **CLI commands fail** — check the **Veyra** output channel and set `veyra.cli.path` when `veyra` is not on `PATH`.
