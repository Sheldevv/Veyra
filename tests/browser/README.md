# Browser tests

These tests start real Chromium through Playwright and exercise the actual Veyra
WebAssembly output and the official website/Playground. They complement the `dotnet test`
suite, which cannot run a browser.

## Setup

```bash
cd tests/browser
npm install
npx playwright install chromium
# Linux only, if Chromium system libraries are missing:
npx playwright install-deps chromium
```

## Browser-wasm application test

```bash
dotnet workload install wasm-tools
veyra publish --project examples/browser-greeter --runtime browser-wasm
veyra serve --project examples/browser-greeter --port 8091 &
BROWSER_APP_URL=http://127.0.0.1:8091/ npm run test:browser-app
```

The test checks that the .NET WebAssembly app boots, runs `main`, reads the embedded
`assets/note.txt` through `Assets.readText`, calls the JavaScript `greet` function through
`std.browser.callText`, and calls the exported Veyra `add(10, 32)` function from JavaScript
through `window.VeyraApp.call`. It also confirms `_framework/dotnet.js`, `app.css` and
`assets/note.txt` are served.

## Website and Playground test

```bash
bash scripts/build-website.sh
python3 -m http.server 8093 --bind 127.0.0.1 --directory website/dist &
WEBSITE_URL=http://127.0.0.1:8093 npm run test:website
```

The test covers page loading and internal links, mobile overflow at 390 px, the mobile
menu, the light/dark theme toggle, docs filtering, honest Downloads/Showcase content, and
the Playground: every built-in example, real compiler diagnostics, runtime errors,
try/catch, the output limit, Stop and worker restart, completion, hover, reset, clear,
layout switching, share URLs and the shared theme. Any server can serve `website/dist` as
long as it sends correct MIME types. `veyra serve --project <any project> --output website/dist`
also works.
