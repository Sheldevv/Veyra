# Standalone Veyra Language Server

Veyra 1.1 ships the existing language server as a CLI command. The implementation lives once,
in `src/Veyra.Cli/LanguageServer` (namespace `Veyra.LanguageServer`), and is shared by:

- `veyra lsp` from the CLI;
- the `Veyra.LanguageServer` compatibility executable;
- the VS Code extension's shared framework-dependent `server/veyra.dll` (launched as `dotnet server/veyra.dll lsp --stdio`);
- the Zed extension, which launches `veyra lsp` from `PATH`.

## Usage

```bash
veyra lsp [--stdio]
veyra lsp --version
veyra lsp --help
```

`--stdio` is the transport (the only supported transport). The process talks LSP 3.x JSON-RPC
over stdin/stdout using `Content-Length` framing. **Stdout carries protocol messages only.**
Logs, warnings and internal errors are written to stderr.

`veyra lsp --version` prints `Veyra Language Server 1.1.0` (sourced from the shared CLI version
constant). Launching from any project directory works: the server resolves `veyra.toml` from
the LSP `initialize` `rootUri`, `rootPath` or `workspaceFolders`, or from the opened document
when no root is supplied.

## Supported features

- `initialize` / `initialized` / `shutdown` / `exit` lifecycle with correct exit codes.
- Document synchronization: `didOpen`, `didChange` (incremental and full), `didSave`, `didClose`.
- Debounced, version-checked `textDocument/publishDiagnostics` notifications sent on stdout;
  logs go to stderr.
- Completion (locals, parameters, members, static members, enum variants, keywords, std
  functions, `using` namespaces and standard modules), hover, go to definition, find
  references, prepare rename/rename, signature help, document symbols, formatting, range
  formatting, semantic tokens (full and range).
- `$/cancelRequest` cancels an in-flight request and returns JSON-RPC error `-32800`
  (`RequestCancelled`) when cancellation wins; completed requests may already have responded.
- `workspace/didChangeWatchedFiles` and `workspace/didChangeConfiguration` invalidate cached
  workspace analysis.
- Project dependencies are resolved via the same package restore path as `veyra build`;
  manifest and dependency restore diagnostics are published with the document diagnostics.

## Protocol behavior

| Condition | Response |
| --- | --- |
| Malformed JSON / framing | JSON-RPC error `-32700` (`Parse error`), connection stays open. |
| Message is not an object, missing or non-string `method` with an `id` | `-32600` (`Invalid Request`). |
| Request before `initialize` | `-32002` (`Server not initialized`). |
| Unknown request method | `-32601` (`Method not found`). |
| Cancelled request | `-32800` (`Request cancelled`). |
| Internal failure | `-32603` with a message; details are logged to stderr. |

`shutdown` responds with `null`, sets the shutting-down state, rejects later requests with
`-32600`, and `exit` terminates. The process exits with code `0` after a clean
`shutdown`/`exit` sequence and `1` if it exits without `shutdown` or receives EOF.

## Editor configuration

VS Code uses the bundled `server/veyra.dll` by default with the installed .NET 10+ runtime; set
`veyra.server.path` to use a custom server, or `veyra.dotnet.path` to select a specific .NET
10+ `dotnet` executable. If the runtime is missing or incompatible the extension shows an
actionable error and does not fall back to an incompatible server. Zed uses the `veyra`
binary on `PATH` and launches `veyra lsp` automatically (see [Zed integration](ZED.md)).

Neovim `lspconfig` example:

```lua
vim.lsp.start({
  name = "veyra-lsp",
  cmd = { "veyra", "lsp", "--stdio" },
  root_dir = vim.fs.dirname(vim.fs.find({ "veyra.toml" }, { upward = true })[1]),
})
```

## Error diagnosis

- If `veyra lsp` exits immediately, run it with `--help`/`--version` and check stderr.
- If the server starts but reports initialization failures, check the stderr log lines prefixed
  `[veyra-lsp]` and any `error VEY5010` message.
- If completions for packages are missing, ensure the project has a `veyra.toml` and run
  `veyra restore` (or let the server restore once); check published diagnostics for `VEY54xx`.

## Validation scope

Automated tests cover in-process language features, a real stdio process for both the
compatibility executable and `veyra lsp`, initialize/shutdown/exit, malformed JSON, unknown
methods, document changes, `using` diagnostics and `using`/std completion. The VS Code
extension is packaged and inspected; it was not activated inside a running VS Code desktop
window in this environment; the framework-dependent server and runtime detection were validated outside VS Code.
