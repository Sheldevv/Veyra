# Migrating from Veyra 1.1.0 to 1.2.0

Veyra 1.2.0 is a backwards-compatible feature release. Existing 1.1.0 source code, manifests
and dependency declarations continue to build without changes.

## Upgrade steps

1. Download the 1.2.0 CLI archive for your platform from the GitHub Releases page (or the
   website Downloads page) and replace the previous CLI folder. Keep `Veyra.Runtime.dll` next
   to `veyra` / `veyra.exe`.
2. Install the updated VS Code extension:

   ```bash
   code --install-extension veyra-language-1.2.0.vsix
   ```

3. Verify versions:

   ```bash
   veyra --version        # veyra 1.2.0
   veyra lsp --version    # Veyra Language Server 1.2.0
   ```

4. Run `veyra restore` and `veyra build` in existing projects to confirm they still compile.
5. Optional browser support: install the `wasm-tools` workload in the .NET 10 SDK Veyra uses:

   ```bash
   dotnet workload install wasm-tools
   veyra dotnet info
   ```

   The Zed extension source is updated to 1.2.0 in `editors/zed`; it is still installed as a
   development extension because its registry publication is pending.

## What is new

- **Browser WebAssembly publishing:** `veyra publish --runtime browser-wasm` publishes a real
  .NET WebAssembly application to `publish/browser-wasm/` with `index.html`, `app.js`,
  `app.css`, `_framework/` and assets. See [WEBASSEMBLY.md](WEBASSEMBLY.md).
- **Local static server:** `veyra serve [--port <1-65535>] [--output <dir>] [--project <dir>]`
  serves browser output on loopback with `application/wasm`, path-traversal protection, URL
  reporting and graceful shutdown.
- **JavaScript interop:** `std.browser` (`call`, `callText`, `callBool`, `callNumber`,
  `callInt`, `callAsync`) calls functions in the published `app.js`, and
  `window.VeyraApp.call` calls exported Veyra functions. See
  [JAVASCRIPT_INTEROP.md](JAVASCRIPT_INTEROP.md).
- **Package discovery:** `veyra search <query> [--take <n>]` queries the NuGet search service
  and lists matching package IDs, versions and descriptions. See [PACKAGE_SEARCH.md](PACKAGE_SEARCH.md).
- **Official website, docs and Playground:** a static site with Learn, Docs, Downloads,
  Showcase, Blog, Packages and a WebAssembly Playground that executes real Veyra code in a
  Worker. See [PLAYGROUND.md](PLAYGROUND.md).
- **Bug fixes:** a stray top-level `}` no longer hangs the parser; it reports `VEY2015` and
  the compilation terminates. Playground fixups also corrected `err.message` in catch blocks,
  class field initializers that reference constructor parameters, enum formatting,
  `text.format`, `text.join` argument order and `std.collections.range`.

## Behavior changes to know

- `--runtime browser-wasm` is now a valid publish target. `--single-file` and `--aot` with
  browser-wasm are rejected with `VEY5443`.
- Publishing browser-wasm validates restored native package assets and native header imports;
  projects with such dependencies fail with `VEY5444` until the native dependency is removed
  for the browser build.
- Browser-wasm publishing needs the `wasm-tools` workload; desktop publish targets do not.
- `veyra serve` uses `VEY5452` for missing browser output and `VEY5453` for an invalid or
  unavailable port. Asset diagnostics and other existing codes are unchanged.
- CLI, compiler, runtime, LSP, VS Code extension, Zed extension metadata and website report
  version 1.2.0. The generated browser dependency metadata references `Veyra.Runtime/1.2.0`.
- Zed extension registry publication is still pending; source is available in `editors/zed`.

## No changes required

- Veyra syntax, standard library calls and existing desktop publish options are unchanged.
- Existing `veyra.toml` manifests stay valid; no new manifest section is required for desktop
  projects, and `[assets]` keeps its meaning.
- NuGet dependencies, lock files (`veyra.lock.json`), `obj/project.assets.json` and package
  cache layout (`packages/<id>/<version>/`) are unchanged.
- Desktop build output layouts (`build/debug`, `build/release`) and publish directories keep
  their 1.1.0 structure.

## Rollback

Keep the previous 1.1.0 CLI archive until you have verified your projects. To roll back,
restore the 1.1.0 folder on `PATH` and the previous VSIX; manifest and source files need no
downgrade edits.
