# Standalone Veyra Language Server

Veyra 1.2 ships the existing language server as a CLI command. The implementation lives once,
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

`veyra lsp --version` prints `Veyra Language Server 1.2.0` (sourced from the shared CLI version
constant). Launching from any project directory works: the server resolves `veyra.toml` from
the LSP `initialize` `rootUri`, `rootPath` or `workspaceFolders`, or from the opened document
when no root is supplied.

## Supported features

- `initialize` / `initialized` / `shutdown` / `exit` lifecycle with correct exit codes.
- Document synchronization: `didOpen`, `didChange` (incremental and full), `didSave`, `didClose`.
- Debounced, version-checked `textDocument/publishDiagnostics` notifications sent on stdout;
  logs go to stderr.
- Completion (locals, parameters, members, static members, enum variants, keywords, std
  functions, `using`/`import` namespaces and standard modules), hover, go to definition, find
  references, prepare rename/rename, signature help (including .NET metadata methods),
  document symbols, formatting, range formatting, semantic tokens (full and range).
- NuGet-backed completion, hover, signature help, type/member resolution and diagnostics for
  package namespaces imported with `import`, `using`, namespace aliases, or written as fully
  qualified names (for example `Raylib_cs.Color` and `Raylib.InitWindow`).
- `$/cancelRequest` cancels an in-flight request and returns JSON-RPC error `-32800`
  (`RequestCancelled`) when cancellation wins; completed requests may already have responded.
- `workspace/didChangeWatchedFiles` and `workspace/didChangeConfiguration` invalidate cached
  workspace analysis.
- Project dependencies are resolved via the same `PackageManager` path as `veyra build` and
  `veyra check`. Restore writes `obj/project.assets.json`; both the compiler and LSP read the
  restored target-framework section's selected compile and native assets from it, including
  direct and transitive packages, and fall back to `veyra.lock.json` when restored assets are
  absent. Restore follows transitive `.nuspec` dependencies compatible with the project's
  `target_framework`, selects `ref/`/`lib/` compile assets and `runtimes/<rid>/` runtime
  assets, reuses the NuGet global package cache, and pins results in `veyra.lock.json`.
- Windows VS Code file URIs encode the drive colon (`file:///c%3A/Users/...`); the server
  normalizes that form to a normal drive path before finding the workspace root, manifest,
  lock file, assets file and package directories. Restored compile assets are resolved from
  the `packageFolders` entries in `obj/project.assets.json`, including project-local package
  directories, and relative lock assembly paths are resolved against the project root.
- Workspace snapshots include a dependency fingerprint derived from the manifest, lock file,
  `obj/project.assets.json` and restored assembly files. Opening an unrestored project
  triggers one restore; a lock, manifest, assets-file or package asset change—including an
  external `veyra restore` or NuGet restore—creates a fresh snapshot on the next request
  without repeated restores per keystroke. Roslyn metadata compilations are cached by
  reference paths and file stamps.
- Manifest and dependency restore diagnostics are published with document diagnostics:
  `VEY5401`/`VEY5402` identify failed or missing packages, `VEY5403` reports missing restored
  files, `VEY5404` reports a transitive version-range mismatch and `VEY5405` points to
  `veyra restore`. Dependency resolution summaries and errors are also written to stderr with
  the `[veyra-lsp]` prefix.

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
  `veyra restore` (or let the server restore once); check published diagnostics for `VEY54xx`
  and stderr for `[veyra-lsp]` lines. Startup logs report the server version, executable,
  assembly hash/path, workspace/project root, manifest path, target framework, lock file
  path, `obj/project.assets.json` path, `packageFolders`, restore status and reference
  source, resolved reference count, lock/assets/resolved assembly names and paths (for
  example `Raylib-cs.dll`), which assemblies were actually loaded into the metadata resolver,
  namespaces indexed from each package assembly, and whether the `Raylib_cs` namespace was
  discovered in metadata. The VS Code extension's output channel also logs the extension version/path and
  the selected/bundled server SHA-256. Confirm the package source is reachable or present
  under `NUGET_PACKAGES`/`~/.nuget/packages`, and check the target framework has a compatible
  `ref/` or `lib/` asset. Restored assets refresh automatically after `veyra restore`,
  manifest edits, `obj/project.assets.json` changes or lock changes. The VS Code extension
  launches only its bundled `server/veyra.dll` unless `veyra.server.path` or
  `VEYRA_SERVER_PATH` is explicitly set; it no longer scans for stale `Veyra.sln` build
  output beside the workspace.

## Validation scope

Automated tests cover in-process language features, a real stdio process for both the
compatibility executable and `veyra lsp`, initialize/shutdown/exit, malformed JSON, unknown
methods, document changes, `using` diagnostics and `using`/std completion, built-in .NET
metadata, real Raylib-cs completion/hover/signature help with `import`, `using` and fully
qualified names, the exact Raylib-cs reproduction with zero semantic diagnostics, direct
`obj/project.assets.json` resolution without a lock file, project-local package folders with
realistic lock and assets files, target-framework/asset refresh, arbitrary and transitive
fixture NuGet packages, Windows VS Code encoded-drive URI normalization, external restore
refresh and missing-package diagnostics. The VS Code extension is packaged and inspected; its extracted
framework-dependent server is exercised through a real stdio LSP client (including Raylib
completion on the exact reproduction), but the extension was not activated inside a running
VS Code desktop window in this environment.
