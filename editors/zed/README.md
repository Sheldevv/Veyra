# Veyra for Zed

Official language support for the [Veyra programming language](https://github.com/Sheldevv/Veyra)
in [Zed](https://zed.dev).

## Features

- `.vey` file recognition with Veyra's `//`, `#` and `/* ... */` comments and 4-space indentation.
- Tree-sitter syntax highlighting for keywords, types, declarations, literals, strings, operators
  and punctuation.
- Bracket matching, auto-closing and surrounding pairs for `{}`, `[]`, `()`, `"..."`,
  backtick interpolated strings and `'...'` character literals.
- Syntax-based indentation and code folding.
- Code outline for functions, methods, classes, structs, enums, enum members, fields, namespaces
  and top-level variables.
- Automatic Language Server Protocol integration by running `veyra lsp` from the installed Veyra
  CLI. The server is the same LSP implementation used by the VS Code extension and provides
  diagnostics, completion, hover, go to definition, find references, document formatting,
  document symbols, signature help, rename and semantic tokens when the installed Veyra version
  supports them.

## Requirements

- [Zed](https://zed.dev) with extension support (recent releases).
- [Veyra](https://github.com/Sheldevv/Veyra/releases) 1.2.0 or newer, with the `veyra` executable
  on your `PATH` together with `Veyra.Runtime.dll` in the same folder.
- For the LSP features, your Zed version must support the bundled extension API
  (`zed_extension_api` 0.7.0).

The extension does not bundle a language server binary. It finds the `veyra` CLI on `$PATH` and
starts `veyra lsp`. This keeps the editor integration in step with the installed compiler.

## Installation

### Install as a development extension

1. Clone the Veyra repository and make sure the `editors/zed` directory is available.
2. Open Zed and run `zed: extensions`.
3. Click **Install Dev Extension** and select the `editors/zed` directory.
4. Open a Veyra project folder (the folder that contains `veyra.toml`).
5. Open a `.vey` file. Zed starts `veyra lsp` for the project.

> **Grammar pin for local installs:** `extension.toml` currently uses `rev = "main"` for the
> grammar repository. Zed clones the grammar from GitHub when installing the extension, so the
> commit that contains `editors/zed/tree-sitter-veyra` must be pushed to `main` first. If you are
> working before pushing, point `[grammars.veyra].repository` at a local `file:///path/to/Veyra`
> checkout and set `rev` to that commit.
>
> **Registry submissions:** the Zed extension registry requires a full commit SHA for the grammar.
> Before submitting, replace `rev = "main"` with the full SHA of the commit that contains the
> grammar directory:
>
> ```bash
> git rev-parse HEAD
> ```

### Configuration

The extension uses `veyra` from `$PATH` by default. To use a specific CLI path or arguments, add
this to your Zed `settings.json`:

```json
{
  "lsp": {
    "veyra-lsp": {
      "binary": {
        "path": "/path/to/veyra"
      }
    }
  }
}
```

To pass custom arguments, include `"arguments": ["lsp"]` (or your arguments). Explicit
`arguments` replace the default `["lsp"]` completely. The language server runs over standard
input/output, so Zed does not need extra flags for normal use.

The language server looks for `veyra.toml` from the project folder or the edited file. Open the
project root as a Zed worktree so project configuration, profiles and dependencies resolve
correctly.

## How it works

- `extension.toml` registers the `veyra` grammar, the `Veyra` language and the `veyra-lsp`
  language server.
- `languages/veyra/config.toml` defines the file suffix, comments, brackets, auto-closing pairs,
  indentation patterns and tab settings.
- `languages/veyra/*.scm` contains Tree-sitter queries for highlighting, brackets, indentation,
  folding and outline.
- `tree-sitter-veyra/` contains the Veyra Tree-sitter grammar (`grammar.js`) and the generated
  C parser (`src/parser.c`) that Zed compiles to WebAssembly at install time.
- `src/lib.rs` is the minimal Rust extension logic. It only chooses the command that starts the
  existing `veyra lsp` server; it does not implement compiler or LSP behavior.

## Development and validation

Grammar generation and validation use the Tree-sitter CLI (for example
`npx tree-sitter-cli` or a local install):

```bash
cd editors/zed/tree-sitter-veyra
tree-sitter generate
tree-sitter build -o /tmp/veyra-parser.so .
tree-sitter test
tree-sitter query ../languages/veyra/highlights.scm path/to/file.vey
```

The grammar is written for the default brace-based Veyra profile and also accepts `function` and
`def` declarations and common keyword-profile operators for highlighting. Layout-based Python
profiles are not fully represented by this grammar.

Building the Rust extension requires Rust with the `wasm32-wasip2` target, which Zed can install
automatically when the extension is installed as a dev extension. The repository does not ship a
prebuilt WASM file.

## Extension registry checklist

- [x] Extension manifest (`extension.toml`) with `id`, `name`, `version`, `schema_version`,
  `authors`, `description` and `repository`.
- [x] Language configuration under `languages/veyra/`.
- [x] Tree-sitter grammar with generated `src/parser.c` committed.
- [x] Minimal Rust extension code that launches the existing language server.
- [ ] Replace the grammar `rev = "main"` with the full commit SHA of the release that contains
  the grammar before opening a pull request against `zed-industries/extensions`.
- [ ] Publish the extension as the root of its own repository. The Zed registry expects
  `extension.toml` at the repository root, while this extension lives in `editors/zed/` of
  the Veyra monorepo. To submit, mirror or copy `editors/zed/` into a standalone repository
  (for example `Sheldevv/veyra-zed`), update `repository` there, change
  `[grammars.veyra].path` to `"tree-sitter-veyra"` (or keep pointing at the monorepo commit),
  and pin `rev` to the full commit SHA.
- [ ] Test the installed extension inside Zed. This repository's environment does not have
  Rust/cargo or Zed installed, so the extension has not been built to WASM or loaded in Zed here.

The repository root contains the MIT `LICENSE` required for registry submissions.

## Limitations

- The grammar targets Veyra's default brace-based syntax. Python-style layout files and
  keyword-delimited Lua-style files may show partial highlighting.
- Highlighting of `${...}` expressions inside backtick interpolated strings is not parsed
  recursively; the whole interpolated string is highlighted as a special string.
- Expression-bodied lambdas and block-bodied lambdas are supported by the language, but the
  grammar treats a block-bodied lambda's `{ ... }` as a collection literal, which can produce
  partial highlighting for `return` inside such a block. The language server still provides
  semantic features.
- The extension requires the `veyra` CLI to be installed separately; it does not download
  binaries from GitHub.
