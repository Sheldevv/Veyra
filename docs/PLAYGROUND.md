# Website and Playground

Veyra 1.2 ships an official static website at `website/` with Home, Learn (13 steps), Docs,
Downloads, Showcase, Blog, Packages and an interactive Playground. The Playground runs real
Veyra code without installing anything.

## Playground architecture

```text
CodeMirror 6 editor (page)
  │ postMessage { id, cmd: "compile" | "run", source }
  ▼
Module Web Worker ── dotnet.js ── VeyraPlayground WebAssembly
                                    ├─ Veyra lexer / parser / semantics / IR
                                    ├─ embedded Veyra.Runtime + reference metadata
                                    └─ managed IR interpreter (output, errors, limits)
```

- The compiler frontend is the real Veyra code compiled to .NET WebAssembly in
  `src/Veyra.Playground` (`VeyraPlayground.compile` and `VeyraPlayground.run` export JSON
  results through `[JSExport]`).
- `Interpreter.cs` executes the canonical IR produced by the real frontend. Programs are not
  translated to JavaScript, and diagnostics are real `VEY` diagnostics.
- The worker compiles and interprets in isolation from the page. `Stop` and the UI timeout
  terminate the Worker; the next run starts a clean Worker.
- The first load downloads the WebAssembly engine from the same site. The site build copies
  `_framework` files (excluding precompressed variants) from the published engine into
  `dist/playground/engine/`.

## Editor features

- Veyra syntax highlighting, line numbers, bracket matching, folding, undo/redo, indentation
  and search.
- Inline diagnostics from the real compiler, plus a diagnostics list with line/column, code,
  message and click-to-jump.
- Completion for keywords, types, built-ins, standard modules and top-level functions in the
  current program.
- Hover information for keywords and declared functions.
- Dark and light themes that follow the site theme, split or stacked layout and an adjustable
  split.

## Controls

- **Run** (or Ctrl/Cmd+Enter) compiles and runs the current code.
- **Stop** terminates the Worker immediately and re-enables Run.
- **Clear output** empties the console.
- **Reset** restores the selected example.
- **Copy code** copies the editor contents. **Share** copies a URL with the source encoded in
  `?code=` using base64url. Shared links are not stored on a server.
- Built-in examples: Hello World, Variables & functions, Collections & lambdas, Classes &
  structs, .NET interop and a Browser-ready app.

## Supported subset

The Playground supports the core language: variables, functions, control flow, classes,
inheritance, structs, enums, match/switch, try/catch/finally and throw, lambdas, lists, sets,
dictionaries, string interpolation, `import std`, and the `std.text`, `std.math` and
`std.collections` modules. Safe `System` interop covers `Console` (Write/WriteLine), `Math`,
`String` (static and instance helpers), `Char`, `Convert`, numeric `Parse` methods and
`StringBuilder` (constructor, Append, AppendLine, ToString).

## Unavailable in the Playground

These produce clear diagnostics instead of failing silently:

- `std.io` and filesystem APIs — no real filesystem in the browser sandbox.
- `std.json` — not enabled in the Playground interpreter in 1.2.
- `std.browser` — the Playground does not expose the website's JavaScript context.
- `std.env` and `std.time` sleep/timers — desktop-only environment access.
- Native header imports, NuGet packages and .NET APIs outside the curated safe set.
- Console input (`readLine`) — no interactive stdin.
- `Assets.load` and other desktop-only APIs.

## Isolation and limits

- **Worker isolation:** user code runs in a separate Worker, never in the page context.
- **Step budget:** 4,000,000 interpreted IR steps.
- **Time limit:** 4 seconds of interpreted execution time, plus a 6.5-second UI timeout that
  terminates the Worker if it does not answer.
- **Call depth:** 400 frames.
- **Output cap:** 200,000 characters; further output stops execution with an output-limit
  error.
- **No network or storage access** from user code.

## Building and deploying the website

Requirements: .NET SDK 10 with `wasm-tools`, Node.js and npm.

```bash
bash scripts/build-website.sh
```

The script publishes `src/Veyra.Playground` in Release to `website/.engine`, installs npm
dependencies on first use, builds the CodeMirror editor bundle and generates the static site
into `website/dist`. To preview locally:

```bash
python3 -m http.server 8093 --bind 127.0.0.1 --directory website/dist
# or serve any published project:
veyra serve --project examples/browser-greeter --output website/dist --port 8080
```

Deploy by uploading `website/dist` to a static host that serves `.wasm` as
`application/wasm` and `.js` as `text/javascript`. The site uses no backend and stores no
user code.

## Browser tests

`tests/browser/website.test.mjs` is a real Chromium test for the site and Playground. It
covers page loads, internal links, mobile layout at 390 px, the mobile menu, theme persistence,
docs filtering, Downloads/Showcase labels, every Playground example, compiler diagnostics,
runtime errors, try/catch, the output cap, Stop and worker restart, completion, hover, reset,
clear, layout, share URLs and the shared theme. See [tests/browser/README.md](../tests/browser/README.md).

## Differences from desktop builds

The Playground interprets Veyra IR; it does not run the C# code generator or the .NET runtime
directly. Native libraries, desktop APIs and full package interop need the CLI. Programs in
the supported subset produce the same results. The Browser-ready example also publishes
unchanged with `veyra publish --runtime browser-wasm`.
