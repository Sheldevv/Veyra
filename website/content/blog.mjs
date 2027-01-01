import { codeBlock, escapeHtml } from '../highlight.mjs';

export const blogPosts = [
  {
    slug: 'v1-2-1',
    kind: 'Release announcement',
    date: '2027-01-01',
    author: 'Veyra maintainers',
    readingTime: '4 min read',
    title: 'Veyra 1.2.1: decimals, numbers, ranges, ** and real input',
    summary: 'Veyra 1.2.1 expands everyday expressiveness with System.Decimal decimals, a tagged number type, native ranged for loops, exponentiation, variadic functions and cross-platform std.io.input() in desktop apps and the browser Playground.',
    html: `
<p>Veyra 1.2.1 is available now. It is a backwards-compatible feature release: existing 1.2.0 projects build without source changes.</p>
<h2>New numeric types</h2>
<p><code>decimal</code> is backed by .NET <code>System.Decimal</code>, preserving decimal scale for money-style arithmetic such as <code>19.99 * (1 + 0.08)</code>. It is a finite-precision type (about 28-29 significant digits), not an arbitrary-precision number. <code>number</code> is a real tagged numeric representation in <code>Veyra.Runtime</code>, accepting integers, floating-point values and decimals, with documented promotion rules and explicit conversions.</p>
<h2>Ranges and exponentiation</h2>
<p>Native ranged loops support <code>0..10</code>, <code>0...10</code>, <code>0..=10</code>, <code>0 until 10</code> and <code>range(start, end, step)</code> with exclusive ends by default. Ranges allocate no collection, handle negative and descending steps, reject a zero step, and stop safely at integer limits. The <code>**</code> operator is right-associative and binds tighter than multiplication and division, so <code>2 ** 3 ** 2</code> is <code>512</code>; unary minus binds lower, so <code>-2 ** 2</code> is <code>-4</code>. Integer, decimal, double and number operands keep their own semantics.</p>
<h2>Variadic functions</h2>
<p>Functions and methods accept zero or more typed trailing arguments with <code>...values: T</code> or the C#-style <code>params values: T[]</code>. Existing lists pass directly; ordinary calls pack into a typed <code>VeyraList</code>. Fixed overloads are preferred on a tie, and ambiguous variadic overloads report <code>VEY3119</code>.</p>
<h2>Real input on desktop and in the browser</h2>
<p><code>std.io.input()</code> supports <code>input(message)</code> returning <code>string</code>, <code>input&lt;T&gt;(message)</code>, <code>input(message, T)</code> and reliable contextual inference such as <code>age: uint = input("Age: ")</code>. Both typed forms share the same parsing and validation implementation. In the Playground, the program pauses, the page shows an input field with the program's prompt, and the submitted value is fed back to the interpreter. The browser bridge replays the run from the start for each submission, which is safe for the console-only Playground but means external side effects would repeat; desktop builds read stdin normally. Filesystem APIs in <code>std.io</code> remain desktop-only.</p>
<h2>Upgrade</h2>
<p>Download Veyra 1.2.1, update the VS Code extension to <code>veyra-language-1.2.1.vsix</code>, and run <code>veyra restore</code> and <code>veyra build</code>. Read the <a href="/docs/migration.html">migration guide</a> and the complete <a href="https://github.com/Sheldevv/Veyra/blob/main/docs/releases/v1.2.1.md">release notes</a>.</p>`,
  },
  {
    slug: 'v1-2-0',
    kind: 'Release announcement',
    date: '2027-01-01',
    author: 'Veyra maintainers',
    readingTime: '4 min read',
    title: 'Veyra 1.2.0: WebAssembly, the official website and the Playground',
    summary: 'Veyra 1.2 adds real browser WebAssembly publishing, veyra serve, JavaScript interop, an official documentation site, and a browser Playground that runs the real Veyra compiler in WebAssembly.',
    html: `
<p>Veyra 1.2.0 is available now. The tagline for this release is <strong>Write Veyra. Access .NET. Ship everywhere.</strong> The language syntax and existing desktop publishing behavior stay compatible with 1.1.0.</p>

<h2>Browser WebAssembly publishing</h2>
<p><code>veyra publish --runtime browser-wasm</code> is a real .NET WebAssembly publish, not just an accepted runtime identifier. Veyra generates a browser entry point and host files, compiles the Veyra program through C# and the .NET WebAssembly toolchain, preserves compiler diagnostics, and copies the published output into <code>publish/browser-wasm/</code>.</p>
${codeBlock(`veyra publish --runtime browser-wasm
veyra serve --port 8080`, { title: 'terminal', lang: 'bash', terminal: `Published HelloBrowser (browser-wasm, browser WebAssembly) -> publish/browser-wasm/index.html\nServing publish/browser-wasm at http://127.0.0.1:8080/` })}
<ul>
  <li>Generate <code>index.html</code>, <code>app.js</code>, <code>app.css</code> and the official <code>_framework/</code> runtime artifacts.</li>
  <li>Embed project assets for the existing <code>Assets.exists/readText/readBytes</code> API and copy them under <code>assets/</code> with stable relative paths.</li>
  <li>Call JavaScript functions from Veyra with <code>std.browser</code>, including synchronous calls, typed conversions, structured JSON values and asynchronous Promise callbacks through <code>callAsync</code>.</li>
  <li>Call exported Veyra functions from JavaScript through <code>window.VeyraApp.call</code>.</li>
  <li>Reject packages with unsupported native browser assets using an actionable <code>VEY5444</code> diagnostic instead of emitting a broken runtime.</li>
</ul>
<p>Browser publishing requires the official .NET workload: <code>dotnet workload install wasm-tools</code>. Normal Windows, Linux and macOS publishing is unchanged.</p>

<h2>Local development server</h2>
<p><code>veyra serve</code> serves <code>publish/browser-wasm/</code> on <code>http://127.0.0.1:8080/</code> by default. It binds loopback only, sends <code>application/wasm</code> for WebAssembly files and other correct static MIME types, rejects path traversal, reports the URL, handles Ctrl+C gracefully and explains how to publish when the output is missing. Pass <code>--port</code> or <code>--output</code> to change the port or folder.</p>

<h2>Official website and documentation</h2>
<p>This site is the official Veyra home: a structured 13-step learning path, documentation written against the implemented compiler, real GitHub download links, verified repository examples, a blog, and package-discovery foundations. Zed extension source is available, but the registry release is not yet published and is labeled that way on the Downloads page.</p>

<h2>An honest Playground</h2>
<p>The Playground does not rewrite Veyra into JavaScript. The real Veyra lexer, parser, semantic analyzer and IR builder are compiled to .NET WebAssembly and run in a browser Web Worker. A managed IR interpreter executes the same canonical IR used for native compilation. The editor uses CodeMirror 6 with Veyra syntax highlighting, line numbers, diagnostics, completion and hover.</p>
<p>Programs run with an instruction limit, a time limit and worker termination for Stop and timeouts. Compiler errors show the real VEY diagnostics with source locations. The Playground supports the language core, collections, lambdas, classes, structs, match, <code>std.math</code>/<code>std.text</code>/<code>std.collections</code> and safe <code>System</code> interop. Native libraries, local filesystem APIs, <code>std.json</code> and live browser interop are intentionally unavailable there and documented in <a href="/docs/playground.html">Playground docs</a>.</p>

<h2>Package discovery</h2>
<p>Dependencies still use NuGet-compatible restore and <code>veyra.lock.json</code>. <code>veyra search &lt;query&gt;</code> queries the NuGet index from the terminal and prints matching packages. Veyra 1.2 does not claim a first-party publishing registry exists; <a href="/packages.html">the packages page</a> describes the remaining work.</p>

<h2>Upgrade from 1.1.0</h2>
<p>Update the CLI, extension and project tooling. Existing manifests, syntax, dependencies and six desktop publish targets continue to work. Read the <a href="/docs/migration.html">1.1.0 → 1.2.0 migration guide</a> and the complete <a href="https://github.com/Sheldevv/Veyra/blob/main/docs/releases/v1.2.0.md">release notes</a>.</p>`,
  },
  {
    slug: 'publishing-veyra-in-the-browser',
    kind: 'Tutorial',
    date: '2027-01-01',
    author: 'Veyra maintainers',
    readingTime: '5 min read',
    title: 'Publishing a Veyra app to the browser with WebAssembly',
    summary: 'A practical walkthrough: install the wasm-tools workload, publish a Veyra project for browser-wasm, add assets, call JavaScript and serve the output locally.',
    html: `
<p>This tutorial builds a small browser application that prints to the page, reads an embedded text asset and calls a JavaScript function. It requires Veyra 1.2 and the .NET 10 SDK with the official WebAssembly workload.</p>

<h2>1. Prepare the tools</h2>
${codeBlock(`veyra --version
dotnet workload install wasm-tools
dotnet workload list`, { title: 'terminal', lang: 'bash', terminal: `veyra 1.2.0\nwasm-tools   10.0.405/10.0.16` })}
<p>The workload provides the .NET WebAssembly runtime packs and the Blazor WebAssembly SDK that Veyra uses as the hosting model. Veyra does not require Blazor components or Electron.</p>

<h2>2. Create the project</h2>
${codeBlock(`[project]
name = "BrowserGreeter"
version = "0.1.0"

[dotnet]
target_framework = "net10.0"

[build]
target = "executable"
configuration = "Debug"
sources = ["src"]

[assets]
directories = ["assets"]`, { title: 'veyra.toml' })}
<p>Add <code>src/main.vey</code> and <code>assets/note.txt</code>:</p>
${codeBlock(`import std
import std.browser

fn main() {
    print("Hello from browser WebAssembly!")
    print("asset: " + Assets.readText("note.txt"))
    print(std.browser.callText("greet", "[\\"Veyra\\"]"))
}`, { title: 'src/main.vey' })}
<p>The asset key is relative to the configured asset directory, so <code>assets/note.txt</code> is addressed as <code>"note.txt"</code> in <code>Assets.readText</code> and is served at <code>assets/note.txt</code> in the published output.</p>

<h2>3. Publish</h2>
${codeBlock(`veyra publish --runtime browser-wasm`, { title: 'terminal', lang: 'bash', terminal: `Including 1 asset file(s).\nPublishing BrowserGreeter for browser-wasm...\nPublished BrowserGreeter (browser-wasm, browser WebAssembly) -> publish/browser-wasm/index.html` })}
<p>The output directory contains <code>index.html</code>, <code>app.js</code>, <code>app.css</code>, <code>_framework/</code> and <code>assets/</code>. Veyra-generated C# and the Veyra runtime are compiled into WebAssembly assemblies inside <code>_framework/</code>.</p>

<h2>4. Add JavaScript functions</h2>
<p>Open <code>app.js</code> in the output directory. The default host registers a few sample functions in the <code>functions</code> object:</p>
${codeBlock(`const functions = {
  greet: (name) => \`Hello, \${name ?? 'world'}!\`,
  add: (a, b) => Number(a) + Number(b),
  platform: () => navigator.userAgent,
  echo: (...args) => args,
};`, { title: 'app.js' })}
<p><code>std.browser.call(name, argsJson)</code> returns the JSON result, <code>callText</code> unquotes JSON strings, and typed helpers convert bools, numbers and integers. Async functions can be invoked with:</p>
${codeBlock(`std.browser.callAsync("fetchMessage", "[]", "onMessage")

fn onMessage(resultJson: string) {
    print("async result: " + resultJson)
}`, { title: 'async.vey' })}
<p>Register an async function in <code>app.js</code> such as <code>fetchMessage: async () => await Promise.resolve("ready")</code>. The callback receives <code>{"ok":true,"value":"ready"}</code> or <code>{"ok":false,"error":"..."}</code>. Calling a Promise-returning function with the synchronous helpers reports an error and tells you to use <code>callAsync</code>.</p>
<p>JavaScript can call exported Veyra top-level functions that use supported primitive, string or JSON values:</p>
${codeBlock(`const total = await window.VeyraApp.call("add", 20, 22); // 42`, { title: 'app.js' })}

<h2>5. Serve locally</h2>
${codeBlock(`veyra serve --port 8080`, { title: 'terminal', lang: 'bash', terminal: `Serving .../publish/browser-wasm at http://127.0.0.1:8080/\nLoopback only. Press Ctrl+C to stop.` })}
<p>The server is loopback-only by default, sets <code>application/wasm</code> for <code>.wasm</code> files and stops cleanly on Ctrl+C. Open the URL in a modern browser with WebAssembly and module Worker support.</p>

<h2>Limits to know</h2>
<ul>
  <li><b>No writable local filesystem.</b> <code>Assets.readText</code> and <code>Assets.readBytes</code> work from embedded resources; <code>Assets.load</code> and <code>std.io</code> file writes need a real filesystem and are desktop-only.</li>
  <li><b>No native package archives in 1.2.</b> Packages with <code>runtimes/browser-wasm/native</code> files (for example Raylib-cs) fail with <code>VEY5444</code>. Use managed packages or JavaScript interop.</li>
  <li><b>No threads or blocking sleep.</b> Use asynchronous JavaScript calls for waiting work.</li>
</ul>
<p>See the full <a href="/docs/browser-wasm.html">Browser WebAssembly guide</a> and <a href="/docs/javascript-interop.html">JavaScript interop reference</a>.</p>`,
  },
  {
    slug: 'inside-the-playground',
    kind: 'Technical article',
    date: '2027-01-01',
    author: 'Veyra maintainers',
    readingTime: '4 min read',
    title: 'Inside the Veyra Playground: real compiler, real IR, no JavaScript rewrite',
    summary: 'How the official Playground runs the Veyra compiler and an IR interpreter in .NET WebAssembly inside an isolated browser Web Worker.',
    html: `
<p>A Playground is only useful if it tells the truth. If it interprets a different language, hides compiler errors, or simulates output, it teaches the wrong thing. Veyra 1.2 takes a different route: the Playground ships the real Veyra frontend and a managed interpreter as .NET WebAssembly.</p>

<h2>Architecture</h2>
<pre class="code" tabindex="0"><code>Browser page (CodeMirror 6)
        │ postMessage { cmd, source }
        ▼
Module Web Worker ── dotnet.js ── VeyraPlayground.wasm
                                     ├── Veyra.Lexer      (real lexer)
                                     ├── Veyra.Parser     (real parser)
                                     ├── Veyra.Semantics  (real analyzer + embedded metadata)
                                     ├── Veyra.IR         (real IR builder)
                                     └── Interpreter      (executes canonical IR)</code></pre>
<p>The Worker imports <code>_framework/dotnet.js</code>, loads the <code>VeyraPlayground</code> assembly exports and exposes two functions to the page: <code>compile(source)</code> returns JSON diagnostics, warnings and top-level function signatures; <code>run(source)</code> compiles and executes the program, returning console output, runtime errors and diagnostics.</p>

<h2>Why an IR interpreter?</h2>
<p>The native compiler lowers Veyra to canonical IR and generates C#. Run that C# in the browser would need Roslyn inside WebAssembly and dynamic assembly loading, which the browser runtime does not support well. Interpreting the same canonical IR avoids a second language implementation: the Playground uses the same lexer, parser, semantic analyzer and IR builder as <code>veyra build</code>. Only the final execution step differs.</p>
<p>Embedded metadata images of <code>Veyra.Runtime.dll</code> and a small set of .NET reference assemblies let semantic analysis resolve <code>Veyra.Std.*</code> and safe <code>System</code> APIs without a filesystem.</p>

<h2>Isolation and limits</h2>
<ul>
  <li><b>Worker isolation.</b> Programs never run in the page context. Stop terminates the Worker and the next run starts a fresh one.</li>
  <li><b>Time limit.</b> The page stops a run after 6.5 seconds by terminating the Worker; the interpreter also checks a 4-second limit and a 4,000,000-step budget.</li>
  <li><b>No network or filesystem.</b> The interpreter exposes no browser or filesystem APIs. <code>std.io</code>, <code>std.json</code> and <code>std.browser</code> report clear errors.</li>
  <li><b>Honest diagnostics.</b> Compiler errors come from the real <code>DiagnosticBag</code> with VEY codes, line and column numbers and ranges.</li>
</ul>

<h2>Editor</h2>
<p>The editor is CodeMirror 6 with a custom Veyra stream language, line numbers, bracket matching, history, search, lint markers, completion from keywords/builtins/program functions, hover signatures and a shared dark/light theme. Shareable URLs encode the source in the query string so a snippet can be reopened without an account or database.</p>
<p>Open the <a href="/playground.html">Playground</a> to try it, or read the <a href="/docs/playground.html">Playground documentation</a> for the exact supported subset.</p>`,
  },
  {
    slug: 'v1-1-0',
    kind: 'Release announcement',
    date: '2026-12-31',
    author: 'Veyra maintainers',
    readingTime: '3 min read',
    title: 'Veyra 1.1.0: standalone LSP, using directives and a richer standard library',
    summary: 'Veyra 1.1 added veyra lsp, using directives, dependency-aware editor tooling, Zed extension source, standard library modules and stronger publishing.',
    html: `
<p>Veyra 1.1.0 focused on the compiler and developer experience while keeping Veyra 1.0 programs and manifests compatible.</p>
<ul>
  <li><b>Standalone language server.</b> <code>veyra lsp</code> exposes the shared server over stdio. The VS Code extension and Zed extension launch it, and VS Code enables automatic completion suggestions for Veyra files.</li>
  <li><b>Dependency-aware LSP.</b> Completion, hover, signature help and diagnostics resolve restored NuGet packages through the same package manager as the compiler.</li>
  <li><b><code>using</code> directives.</b> Bring Veyra namespaces, .NET namespaces and standard modules into unqualified scope with aliases and collision handling.</li>
  <li><b>Standard library modules.</b> <code>std.io</code>, <code>std.text</code>, <code>std.collections</code>, <code>std.math</code>, <code>std.time</code>, <code>std.json</code> and <code>std.env</code> join the existing <code>import std</code> functions.</li>
  <li><b>Zed extension source.</b> Tree-sitter grammar, highlighting, outline and LSP startup live in <code>editors/zed</code>.</li>
</ul>
<p>Read the full <a href="https://github.com/Sheldevv/Veyra/blob/main/docs/releases/v1.1.0.md">v1.1.0 release notes</a>.</p>`,
  },
];
