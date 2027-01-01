# Zed integration

The official Zed extension source lives in [`editors/zed`](../editors/zed). It is a real Zed
extension using the Rust `zed_extension_api` for configuration and the Veyra CLI for the
language server. The language server itself is not rewritten in Rust; the extension starts
`veyra lsp`.

## Layout

```text
editors/zed/
  extension.toml              Extension manifest (version 1.1.0)
  Cargo.toml, src/lib.rs      Rust glue: resolves `veyra` on PATH or settings, launches `veyra lsp`
  languages/veyra/
    config.toml               .vey file recognition, comments, brackets/auto-closing, indentation
    highlights.scm            Tree-sitter syntax highlighting
    brackets.scm, indents.scm, folds.scm, outline.scm
  tree-sitter-veyra/          Grammar (grammar.js, generated parser.c, queries, corpus)
  README.md                   Installation, configuration and registry notes
```

## Features

- `.vey` recognition and Veyra comments (`//`, `#`, `/* ... */`), indentation, bracket
  matching, auto-closing and surrounding pairs.
- Tree-sitter grammar and highlight/outline/fold/indent/bracket queries.
- Automatic LSP startup using `veyra lsp`; project root detection comes from `veyra.toml` via
  the language server's `initialize` root handling. Supports diagnostics, completion, hover,
  go to definition, find references, document symbols, formatting, signature help, semantic
  tokens and rename as provided by the existing server.
- `lsp.veyra-lsp.binary.path` and `binary.arguments` settings override the CLI path/arguments;
  by default `veyra` (or `veyra.exe`) is resolved from `$PATH` and `["lsp"]` is passed.

## Install as a development extension

1. Install Veyra 1.1.0 and ensure `veyra` plus `Veyra.Runtime.dll` are in the same folder on
   `PATH`.
2. Clone the repository (the commit containing `editors/zed/tree-sitter-veyra` must be
   available where Zed can clone it from; locally you can point the grammar repository at a
   local checkout).
3. In Zed run `zed: extensions` → **Install Dev Extension** → select `editors/zed`.
4. Open a folder containing `veyra.toml` and a `.vey` file. Zed starts `veyra lsp`.

## Registry submission

`extension.toml` currently pins the grammar to `rev = "main"` for development. The Zed
extension registry requires a full commit SHA. Before submitting:

1. Push the commit that contains `editors/zed/tree-sitter-veyra`.
2. Replace `rev = "main"` with the full SHA (`git rev-parse HEAD`).
3. Build/verify the extension with Zed's extension tooling and the registry checks.

## Validation performed in this environment

- Tree-sitter grammar generated and compiled into the native parser library with the
  `tree-sitter` CLI; sample corpus tests and highlight/outline/bracket/fold/indent queries
  compiled and matched.
- `extension.toml`, `languages/veyra/config.toml`, `Cargo.toml` and grammar metadata parsed and
  validated.
- The launch contract was inspected and covered by Rust unit tests in `src/lib.rs`; the LSP
  it launches (`veyra lsp`) is tested separately over real stdio.

## Package dependencies

The Zed extension launches the shared `veyra lsp` server, so NuGet dependencies declared in
`veyra.toml`—including Raylib-cs, transitive packages and arbitrary compatible packages—use
the same restore, target-framework asset selection and metadata pipeline as `veyra build`.
IntelliSense refreshes after `veyra restore`, manifest/lock edits or restored package asset
changes; missing or unrestored packages appear as `VEY54xx` diagnostics. No manual DLL paths
or Zed-specific package configuration are needed beyond a restored project (or letting the
server perform the initial restore).

## Limitations

- The Rust extension WASM was **not compiled** and the extension was **not installed or run
  inside Zed** in this environment because `cargo`/Rust and Zed are not available here. Do not
  treat the extension as Zed-tested until it has been installed in Zed on a machine with the
  toolchain.
- The extension does not bundle `veyra` or `veyra lsp`; the CLI must be installed on `PATH`
  (or configured in Zed settings).
