# Browser WebAssembly

Veyra 1.2 publishes browser applications with real .NET WebAssembly tooling:

```bash
dotnet workload install wasm-tools
veyra publish --runtime browser-wasm
veyra serve
```

`veyra publish --runtime browser-wasm` generates a browser entry point and host page, compiles
the Veyra program through C# and the official .NET WebAssembly SDK
(`Microsoft.NET.Sdk.BlazorWebAssembly`), and copies the published static files into
`publish/browser-wasm/`. No Blazor components or placeholder runtime files are generated.

## Prerequisites

- .NET SDK 10 that Veyra uses (`veyra dotnet info` shows the selected host).
- The `wasm-tools` workload installed in that SDK:

  ```bash
  dotnet workload install wasm-tools
  dotnet workload list
  ```

`veyra publish --runtime browser-wasm --verbose` prints the publish progress and the final
output path.

## Output

```text
publish/
└── browser-wasm/
    ├── index.html          host page
    ├── app.js              host module, bridge, exported Veyra functions object
    ├── app.css             host styles
    ├── _framework/         .NET WebAssembly runtime, assemblies, dotnet.js, boot files
    └── assets/             project assets at relative paths (when assets exist)
```

The .NET SDK may also write precompressed `.br` and `.gz` variants next to `index.html`,
`app.js`, `app.css`, assets and framework files. `_framework/` comes from the real SDK
publish output.

## Generated host

- `index.html` loads `app.css`, shows the application title and loads `app.js` as an ES module.
- `app.js` imports `./_framework/dotnet.js`, creates the .NET runtime, obtains the
  `VeyraBrowserExports` assembly exports, configures `window.VeyraBridge`, exposes
  `window.VeyraApp.call(functionName, ...args)`, runs the Veyra entry point and forwards
  `Console` output to the page and the browser console.
- Veyra calls JavaScript through the `functions` object in `app.js` using `std.browser`
  (see [JAVASCRIPT_INTEROP.md](JAVASCRIPT_INTEROP.md)).

## Assets in the browser

Files configured in `[assets] directories` and `[assets] files` are embedded in the application
assembly as `veyra.assets/<key>` and copied to `publish/browser-wasm/assets/<key>`. Embedded
assets work without a filesystem:

```veyra
import std

fn main() {
    if Assets.exists("note.txt") {
        print(Assets.readText("note.txt"))
    }
    bytes = Assets.readBytes("data.bin")
    print("first byte=" + toString(bytes[0]))
}
```

`Assets.load(path)` extracts to a local file path and is desktop-only. Browsers do not expose
a general writable filesystem to WebAssembly in Veyra 1.2: `std.io`, `std.env` and `std.json`
are not supported in browser-wasm. Use JavaScript interop and the browser's own APIs for
storage, downloads or network access.

## Dependency validation

Before publishing, Veyra checks restored lock metadata and native header imports. The check is
generic and never special-cases a package name:

- Native files selected for `browser-wasm` (for example a package's
  `runtimes/browser-wasm/native` library) fail with `VEY5444`, naming the package and asset.
- Packages with native files that exist only for desktop runtimes fail with `VEY5444`, because
  native code cannot run in the browser.
- Native header imports (`import "x.h" @link("x")`) fail with `VEY5444`.

Managed-only packages work normally. For example, Raylib-cs has native assets, so it triggers
`VEY5444`; use JavaScript interop or a managed library for browser builds and keep native
packages for desktop targets.

## Serve locally

```bash
veyra serve                     # publish/browser-wasm on http://127.0.0.1:8080/
veyra serve --port 8081
veyra serve --project path/to/project
veyra serve --output website/dist
```

`veyra serve` is a static server that:

- binds to loopback only (`127.0.0.1`),
- serves `publish/browser-wasm/` by default and reports the URL,
- sends `application/wasm` for `.wasm`, `text/javascript` for `.js`, `text/css` for `.css`,
  correct types for common web assets and `application/octet-stream` otherwise,
- uses `index.html` for `/`,
- rejects path traversal attempts outside the served root,
- supports `HEAD` and returns `404` for missing files,
- stops gracefully on Ctrl+C (or cancellation).

Errors: `VEY5452` when the output folder or `index.html` is missing (publish first or pass
`--output`), `VEY5453` for a non-numeric/out-of-range port or a bind failure.

Do not open `index.html` with `file://`; ES modules and WebAssembly fetching require HTTP.

## Hosting

Upload the contents of `publish/browser-wasm/` to any static host. Serve `.wasm` as
`application/wasm`, serve `index.html` for the directory root, and optionally serve
precompressed `.br`/`.gz` files when the client supports them.

## Publish options and limits in 1.2

- `--single-file` and `--aot` are desktop-only and rejected for `browser-wasm` with `VEY5443`.
- `--self-contained`, `--framework-dependent`, `--runtime all`, desktop runtimes, single-file
  publishing, assets, manifests and cache behavior keep their existing behavior.
- No native package libraries, no Veyra threads, no blocking `sleep`, and no writable local
  filesystem in the browser.
- Console output appears on the page and in the browser developer console.
- JavaScript calls are synchronous unless made with `std.browser.callAsync`.
