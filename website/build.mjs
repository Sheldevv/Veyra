import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { build as esbuild } from 'esbuild';
import { escapeHtml, highlightVeyra, codeBlock } from './highlight.mjs';
import { docs, docCategories } from './content/docs.mjs';
import { learnSteps } from './content/learn.mjs';
import { blogPosts } from './content/blog.mjs';
import { showcases, packages, downloads, VERSION } from './content/site.mjs';

const here = path.dirname(fileURLToPath(import.meta.url));
const root = path.resolve(here, '..');
const dist = path.join(here, 'dist');
const publicDir = path.join(here, 'public');
const assetsDir = path.join(here, 'assets');

const GITHUB = 'https://github.com/Sheldevv/Veyra';
const RELEASES = `${GITHUB}/releases`;
const RELEASE = `${RELEASES}/tag/v${VERSION}`;
const DOWNLOAD = `${RELEASES}/download/v${VERSION}`;

function logoMark() {
  return `<svg class="brand-mark" viewBox="0 0 28 28" fill="none" aria-hidden="true"><rect x="1" y="1" width="26" height="26" rx="7" stroke="currentColor" stroke-opacity=".28"/><path d="M7 8.5 14 21l7-12.5h-4.1L14 14.2 11.1 8.5H7Z" fill="currentColor"/><circle cx="21.5" cy="7.5" r="2" fill="var(--accent)"/></svg>`;
}

const NAV = [
  ['Learn', '/learn.html', 'learn'],
  ['Docs', '/docs.html', 'docs'],
  ['Playground', '/playground.html', 'playground'],
  ['Downloads', '/downloads.html', 'downloads'],
  ['Showcase', '/showcase.html', 'showcase'],
  ['Blog', '/blog.html', 'blog'],
  ['Packages', '/packages.html', 'packages'],
];

function layout({ title, description, canonicalPath, active = '', body, bodyClass = '', scripts = [], head = '' }) {
  const fullTitle = title ? `${title} · Veyra` : 'Veyra — Write Veyra. Access .NET. Ship everywhere.';
  const nav = NAV.map(([label, href, key]) => `<a href="${href}"${active === key ? ' aria-current="page"' : ''}>${label}</a>`).join('');
  return `<!DOCTYPE html>
<html lang="en" data-theme="dark">
<head>
  <meta charset="utf-8">
  <meta name="viewport" content="width=device-width, initial-scale=1">
  <title>${escapeHtml(fullTitle)}</title>
  <meta name="description" content="${escapeHtml(description)}">
  <meta name="theme-color" content="#090b0e">
  <meta property="og:title" content="${escapeHtml(fullTitle)}">
  <meta property="og:description" content="${escapeHtml(description)}">
  <meta property="og:type" content="website">
  <link rel="icon" href="/assets/favicon.svg" type="image/svg+xml">
  <link rel="stylesheet" href="/assets/styles.css">
  ${head}
</head>
<body${bodyClass ? ` class="${bodyClass}"` : ''}>
  <a class="skip-link" href="#main">Skip to content</a>
  <header class="site-header">
    <div class="container header-inner">
      <a class="brand" href="/index.html" aria-label="Veyra home">${logoMark()}<span>Veyra</span><small>v${VERSION}</small></a>
      <nav class="nav" id="site-nav" aria-label="Primary navigation">${nav}<a class="nav-github" href="${GITHUB}" rel="noopener">GitHub ↗</a></nav>
      <div class="header-tools">
        <button type="button" class="icon-btn" data-theme-toggle aria-label="Switch to light theme">Light</button>
        <button type="button" class="icon-btn menu-btn" aria-controls="site-nav" aria-expanded="false" aria-label="Open menu">Menu</button>
      </div>
    </div>
  </header>
  <main id="main">${body}</main>
  <footer class="site-footer">
    <div class="container">
      <div class="footer-grid">
        <div class="footer-brand">
          <a class="brand" href="/index.html">${logoMark()}<span>Veyra</span></a>
          <p>A small, fast programming language with a real .NET 10 compiler. Write Veyra. Access .NET. Ship everywhere.</p>
        </div>
        <div class="footer-cols">
          <div class="footer-col"><h4>Product</h4><a href="/learn.html">Learn</a><a href="/playground.html">Playground</a><a href="/downloads.html">Downloads</a><a href="/showcase.html">Showcase</a></div>
          <div class="footer-col"><h4>Documentation</h4><a href="/docs/language.html">Language</a><a href="/docs/browser-wasm.html">Browser WebAssembly</a><a href="/docs/javascript-interop.html">JavaScript interop</a><a href="/docs/cli.html">CLI reference</a></div>
          <div class="footer-col"><h4>Project</h4><a href="${GITHUB}" rel="noopener">GitHub</a><a href="${RELEASES}" rel="noopener">Releases</a><a href="/blog.html">Blog</a><a href="/packages.html">Packages</a></div>
          <div class="footer-col"><h4>Legal</h4><a href="${GITHUB}/blob/main/LICENSE" rel="noopener">MIT License</a><a href="${GITHUB}/issues" rel="noopener">Issues</a></div>
        </div>
      </div>
      <div class="footer-bottom"><span>Veyra ${VERSION} · Built with Veyra.</span><span>Open source on GitHub</span></div>
    </div>
  </footer>
  <script src="/assets/site.js" defer></script>
  ${scripts.map((s) => `<script type="module" src="${s}"></script>`).join('\n  ')}
</body>
</html>`;
}

function write(relative, html) {
  const target = path.join(dist, relative);
  fs.mkdirSync(path.dirname(target), { recursive: true });
  fs.writeFileSync(target, html);
}

function copyDir(source, target, filter = () => true) {
  if (!fs.existsSync(source)) return;
  fs.mkdirSync(target, { recursive: true });
  for (const entry of fs.readdirSync(source, { withFileTypes: true })) {
    const from = path.join(source, entry.name);
    const to = path.join(target, entry.name);
    if (entry.isDirectory()) copyDir(from, to, filter);
    else if (filter(entry.name, from)) { fs.copyFileSync(from, to); }
  }
}

function pageHead(eyebrow, title, description) {
  return `<section class="page-head"><div class="container"><div class="eyebrow">${eyebrow}</div><h1>${title}</h1><p>${description}</p></div></section>`;
}

// ---------------------------------------------------------------- home
function buildHome() {
  const heroCode = `import System
import std

class Greeting(name: string) {
    fn message() -> string {
        return "Hello, " + self.name + "!"
    }
}

fn main() {
    app = Greeting("Veyra")
    Console.WriteLine(app.message())
    Console.WriteLine("2 + 3 = " + toString(Math.Max(2, 5)))
}`;
  const features = [
    ['01', 'A language built for momentum', 'Clean braces, optional type annotations, classes, structs, enums, match expressions, lambdas and a growing standard library. Familiar on day one.', '/learn.html', 'Start the learning path →'],
    ['02', 'Real .NET interoperability', 'Import .NET namespaces and call their types directly. Packages restore from NuGet and are resolved by the same compiler pipeline. Existing C# libraries are first-class.', '/docs/dotnet-interop.html', 'Read the interop guide →'],
    ['03', 'Publish for desktop and the browser', 'One project file targets Windows, Linux, macOS and browser-wasm. Browser publishing emits a real .NET WebAssembly app with _framework artifacts and a local dev server.', '/docs/browser-wasm.html', 'Explore WebAssembly →'],
    ['04', 'One compiler pipeline, end to end', 'Lexer, parser, semantic analyzer, canonical IR and C# code generation. Diagnostics keep stable VEY codes and original source locations.', '/docs/compiler.html', 'See compiler behavior →'],
    ['05', 'Editor integration that understands projects', 'A standalone LSP server powers completion, hover, definitions, references, rename, formatting and diagnostics. Extensions exist for VS Code and Zed.', '/docs/editors.html', 'Set up your editor →'],
    ['06', 'Experiment before you install', 'The official Playground runs the real Veyra compiler and IR interpreter compiled to .NET WebAssembly inside a browser Web Worker. No simulation, no JavaScript rewrite.', '/playground.html', 'Open the Playground →'],
  ].map(([num, title, body, href, link]) => `<article class="feature"><span class="num">${num}</span><h3>${title}</h3><p>${body}</p><a href="${href}">${link}</a></article>`).join('');
  const platforms = [
    ['Desktop', 'Windows x64 · x86 · ARM64', 'Self-contained or framework-dependent executables, single-file publishing and Native AOT options.', 'Stable'],
    ['Desktop', 'Linux x64 · ARM64 · musl', 'glibc and musl targets for x64 and ARM64, plus ARM builds.', 'Stable'],
    ['Desktop', 'macOS Intel · Apple Silicon', 'x64 and ARM64 macOS applications using the same project manifest.', 'Stable'],
    ['browser', 'Browser WebAssembly', 'Real .NET WebAssembly output with an HTML/JS/CSS host, JavaScript interop and the veyra serve development server.', 'New in 1.2'],
  ].map(([kind, title, body, tag]) => `<div class="platform-card${kind === 'browser' ? ' browser' : ''}"><span class="tag">${tag}</span><h3>${title}</h3><p>${body}</p></div>`).join('');
  const body = `
<section class="hero"><div class="container">
  <div class="hero-grid">
    <div class="hero-copy">
      <div class="eyebrow">Veyra ${VERSION} · Open-source language</div>
      <h1>Write Veyra. <span>Access .NET.</span> Ship everywhere.</h1>
      <p class="lede">A compact, readable language that compiles through a real .NET toolchain. Build apps for Windows, Linux, macOS and the browser — or try the compiler right now in your browser.</p>
      <div class="actions">
        <a class="btn btn-primary" href="/playground.html">Open the Playground</a>
        <a class="btn" href="/learn.html">Start learning</a>
        <a class="btn btn-ghost" href="${GITHUB}" rel="noopener">View on GitHub ↗</a>
      </div>
      <ul class="hero-meta"><li>Real .NET 10 compiler</li><li>NuGet dependencies</li><li>browser-wasm target</li><li>MIT licensed</li></ul>
    </div>
    <div class="hero-code">
      ${codeBlock(heroCode, { title: 'hello.vey', terminal: 'Hello, Veyra!\n2 + 3 = 5' })}
    </div>
  </div>
  <div class="hero-foot"><span><strong>Current release:</strong> Veyra ${VERSION} — WebAssembly, website &amp; Playground</span><span><a href="/downloads.html">Downloads</a> · <a href="/blog/v1-2-0.html">Release notes</a> · <a href="/docs/browser-wasm.html">WebAssembly docs</a></span></div>
</div></section>

<section class="section"><div class="container">
  <div class="section-head"><div><div class="section-label">Why Veyra</div><h2>Small syntax. Serious toolchain.</h2></div><p>Veyra keeps the language approachable while keeping the infrastructure real: diagnostics, dependency restore, cross-platform publishing, editor tooling and a browser runtime.</p></div>
  <div class="feature-grid">${features}</div>
</div></section>

<section class="section"><div class="container">
  <div class="section-head"><div><div class="section-label">Platform support</div><h2>One manifest. Every target.</h2></div><p><code>veyra publish --runtime &lt;rid&gt;</code> produces desktop builds; <code>--runtime browser-wasm</code> publishes a .NET WebAssembly application into <code>publish/browser-wasm/</code>.</p></div>
  <div class="platform-grid">${platforms}</div>
</div></section>

<section class="section"><div class="container split">
  <div>
    <div class="section-label">Developer experience</div>
    <h2>Feedback close to your cursor.</h2>
    <p>Veyra ships a standalone language server over stdio. The VS Code extension and the Zed extension both launch the same server, so diagnostics and completion follow the installed compiler instead of drifting from it.</p>
    <ul class="check-list">
      <li><strong>Compiler diagnostics</strong> with stable VEY codes, source spans and actionable messages.</li>
      <li><strong>Dependency-aware completion</strong> for packages restored from NuGet, including transitive references.</li>
      <li><strong>Formatting, symbols, references and rename</strong> from the same LSP server.</li>
      <li><strong>Playground editor</strong> with Veyra syntax highlighting, diagnostics, completion and hover.</li>
    </ul>
    <div class="actions" style="margin-top:24px"><a class="btn" href="/docs/editors.html">Editor setup</a><a class="btn btn-ghost" href="/playground.html">Try the Playground →</a></div>
  </div>
  <div>
    ${codeBlock(`# Create, run, publish
veyra new hello
cd hello
veyra run

# Desktop build
veyra publish --runtime linux-x64

# Browser WebAssembly + local server
dotnet workload install wasm-tools
veyra publish --runtime browser-wasm
veyra serve --port 8080`, { title: 'terminal', lang: 'bash' })}
  </div>
</div></section>

<section class="section"><div class="container">
  <div class="section-head"><div><div class="section-label">Getting started</div><h2>From zero to running in three steps.</h2></div><p>Install the CLI, scaffold a project and publish for your target. No editor setup is required to start.</p></div>
  <div class="steps">
    <div class="step-card"><span class="step-num">STEP 01</span><h3>Install the CLI</h3><p>Download a build for Windows, Linux or macOS and put the extracted folder on your PATH.</p><pre>veyra --version
veyra dotnet install</pre></div>
    <div class="step-card"><span class="step-num">STEP 02</span><h3>Create a project</h3><p>Scaffold a manifest and source file, then run it with the .NET SDK managed by Veyra.</p><pre>veyra new hello
cd hello
veyra run</pre></div>
    <div class="step-card"><span class="step-num">STEP 03</span><h3>Publish</h3><p>Build for a desktop runtime identifier, or publish a browser WebAssembly app and serve it locally.</p><pre>veyra publish --runtime linux-x64
veyra publish --runtime browser-wasm
veyra serve</pre></div>
  </div>
</div></section>

<section class="section"><div class="container"><div class="cta-band"><div><div class="section-label">Built with Veyra</div><h2>Read the code. Run the compiler. Ship the binary.</h2><p>Explore the documentation, experiment in the Playground, or download Veyra ${VERSION} and build something real.</p></div><div class="actions"><a class="btn btn-primary" href="/playground.html">Open Playground</a><a class="btn" href="/downloads.html">Download ${VERSION}</a><a class="btn btn-ghost" href="/docs.html">Documentation →</a></div></div></div></section>`;
  write('index.html', layout({ description: 'Veyra is a small, fast programming language with a real .NET 10 compiler. Write Veyra. Access .NET. Ship everywhere.', canonicalPath: '/index.html', active: '', body }));
}

// ---------------------------------------------------------------- learn
function buildLearn() {
  const toc = learnSteps.map((step, index) => `<a href="#step-${index + 1}">${index + 1}. ${escapeHtml(step.title)}</a>`).join('');
  const steps = learnSteps.map((step, index) => `<section class="learn-step" id="step-${index + 1}">
  <div class="step-kicker">Step ${String(index + 1).padStart(2, '0')} / ${learnSteps.length}</div>
  <h2>${escapeHtml(step.title)}</h2>
  ${step.html}
  ${step.code ? codeBlock(step.code, { title: step.file || 'main.vey', terminal: step.output || null }) : ''}
</section>`).join('');
  const body = `${pageHead('Learn', `Learn Veyra in ${learnSteps.length} steps`, 'A practical path from installation to browser WebAssembly. Every example runs with the Veyra 1.2 compiler; the Playground supports a subset without local files or native libraries.')}
<div class="container docs-shell">
  <aside class="docs-sidebar" aria-label="Learning path"><div class="docs-nav"><div class="docs-nav-group"><h3>Learning path</h3>${toc}</div></div></aside>
  <div class="prose"><div class="learn-progress">${learnSteps.length} steps · about 35 minutes · no prior Veyra knowledge needed</div>${steps}
  <div class="doc-prevnext"><a href="/playground.html"><small>Practice</small>Open the Playground →</a><a href="/docs.html"><small>Go deeper</small>Browse documentation →</a></div></div>
</div>`;
  write('learn.html', layout({ title: 'Learn', description: 'Learn Veyra step by step: installation, syntax, functions, classes, collections, .NET interop, publishing and browser WebAssembly.', canonicalPath: '/learn.html', active: 'learn', body }));
}

// ---------------------------------------------------------------- docs
function buildDocs() {
  const groups = docCategories.map((category) => {
    const items = docs.filter((doc) => doc.category === category).map((doc) => `<a href="/docs/${doc.slug}.html">${escapeHtml(doc.title)}</a>`).join('');
    return `<div class="docs-nav-group"><h3>${escapeHtml(category)}</h3>${items}</div>`;
  }).join('');
  const cards = docs.map((doc) => `<a class="docs-card" href="/docs/${doc.slug}.html"><span class="badge">${escapeHtml(doc.category)}</span><h3>${escapeHtml(doc.title)}</h3><p>${escapeHtml(doc.summary)}</p></a>`).join('');
  const indexBody = `${pageHead('Documentation', 'Veyra documentation', 'Reference material for Veyra 1.2: the language, toolchain, publishing targets, browser WebAssembly, JavaScript interop, editor integration and troubleshooting. Written against the implemented compiler.')}
<div class="container docs-shell">
  <aside class="docs-sidebar" aria-label="Documentation navigation"><input class="docs-search" id="docs-search" type="search" placeholder="Filter topics…" aria-label="Filter documentation topics"><nav class="docs-nav">${groups}</nav></aside>
  <div class="prose"><input class="sr-only" tabindex="-1" aria-hidden="true"><div class="docs-index-grid">${cards}</div><p id="docs-empty" class="muted" hidden>No documentation topic matches that filter.</p></div>
</div>`;
  write('docs.html', layout({ title: 'Documentation', description: 'Veyra 1.2 documentation: language, standard library, CLI, .NET interop, browser WebAssembly, JavaScript interop and editors.', canonicalPath: '/docs.html', active: 'docs', body: indexBody }));
  docs.forEach((doc, index) => {
    const sidebarGroups = docCategories.map((category) => {
      const items = docs.filter((entry) => entry.category === category).map((entry) => `<a href="/docs/${entry.slug}.html"${entry.slug === doc.slug ? ' aria-current="page"' : ''}>${escapeHtml(entry.title)}</a>`).join('');
      return `<div class="docs-nav-group"><h3>${escapeHtml(category)}</h3>${items}</div>`;
    }).join('');
    const previous = docs[index - 1];
    const next = docs[index + 1];
    const navPrev = previous ? `<a href="/docs/${previous.slug}.html"><small>Previous</small>← ${escapeHtml(previous.title)}</a>` : '<span></span>';
    const navNext = next ? `<a href="/docs/${next.slug}.html"><small>Next</small>${escapeHtml(next.title)} →</a>` : '<span></span>';
    const body = `${pageHead(doc.category, escapeHtml(doc.title), escapeHtml(doc.summary))}
<div class="container docs-shell">
  <aside class="docs-sidebar" aria-label="Documentation navigation"><nav class="docs-nav">${sidebarGroups}</nav></aside>
  <article class="prose">
    <div class="doc-meta"><span class="badge accent">Veyra ${VERSION}</span><span class="badge">${escapeHtml(doc.category)}</span>${doc.badge ? `<span class="badge green">${escapeHtml(doc.badge)}</span>` : ''}</div>
    ${doc.html}
    <div class="doc-prevnext">${navPrev}${navNext}</div>
  </article>
</div>`;
    write(`docs/${doc.slug}.html`, layout({ title: doc.title, description: doc.summary, canonicalPath: `/docs/${doc.slug}.html`, active: 'docs', body }));
  });
}

// ---------------------------------------------------------------- downloads
function buildDownloads() {
  const rows = downloads.map((item) => `<tr><td class="os">${escapeHtml(item.os)}</td><td><a href="${DOWNLOAD}/${escapeHtml(item.file)}" rel="noopener">${escapeHtml(item.file)}</a></td><td class="note">${escapeHtml(item.note)}</td></tr>`).join('');
  const body = `${pageHead('Downloads', `Download Veyra ${VERSION}`, `Official builds are attached to the <a href="${RELEASE}" rel="noopener">v${VERSION} GitHub release</a>. These links point directly to the release assets; no third-party mirror is used.`)}
<div class="container" style="padding:34px 0 64px">
  <div class="two-col">
    <div class="prose">
      <h2 style="margin-top:0;padding-top:0;border-top:0">CLI releases</h2>
      <p>Each archive contains the <code>veyra</code> CLI, compiler and runtime files. Extract the archive and add its folder to <code>PATH</code>.</p>
      <table class="download-table"><thead><tr><th>Platform</th><th>Asset</th><th>Notes</th></tr></thead><tbody>${rows}</tbody></table>
      <div class="callout"><strong>Verify your download.</strong> Compare the SHA-256 checksum of each archive with <a href="${DOWNLOAD}/SHA256SUMS.txt" rel="noopener">SHA256SUMS.txt</a>. On Windows use <code>Get-FileHash &lt;file&gt; -Algorithm SHA256</code>; on Linux use <code>sha256sum &lt;file&gt;</code>; on macOS use <code>shasum -a 256 &lt;file&gt;</code>.</div>
      <h2>Install and verify</h2>
      ${codeBlock(`# Linux / macOS
tar -xzf veyra-${VERSION}-linux-x64.tar.gz
export PATH="$PWD/veyra-${VERSION}-linux-x64:$PATH"
veyra --version

# Windows PowerShell
Expand-Archive .\\veyra-${VERSION}-win-x64.zip -DestinationPath .\\veyra
.\\veyra\\veyra.exe --version`, { title: 'terminal', lang: 'bash', terminal: `veyra ${VERSION}` })}
      <h2>VS Code extension</h2>
      <p>The official extension adds <code>.vey</code> language support and starts the Veyra language server. Install the packaged VSIX from the release:</p>
      ${codeBlock(`code --install-extension veyra-language-${VERSION}.vsix`, { title: 'terminal', lang: 'bash' })}
      <p>You can also run <code>veyra setup vscode</code> in a project folder to write recommended editor configuration.</p>
      <h2>Zed extension</h2>
      <div class="callout warn"><strong>Source available, registry release not yet published.</strong> The Zed extension lives in <a href="${GITHUB}/tree/main/editors/zed" rel="noopener">editors/zed</a> and includes a Tree-sitter grammar, highlighting, outline and LSP startup via <code>veyra lsp</code>. The registry requires a pinned grammar commit and a separate repository; until that submission is complete, install it as a development extension in Zed. See the <a href="/docs/editors.html">editor guide</a>.</div>
      <h2>Browser WebAssembly dependencies</h2>
      <p>Building a <code>browser-wasm</code> app needs the official .NET WebAssembly workload in addition to the .NET SDK:</p>
      ${codeBlock(`veyra dotnet install
dotnet workload install wasm-tools
veyra publish --runtime browser-wasm
veyra serve --port 8080`, { title: 'terminal', lang: 'bash', terminal: `Serving publish/browser-wasm at http://127.0.0.1:8080/` })}
      <h2>Source and other versions</h2>
      <p>Every release is listed on the <a href="${RELEASES}" rel="noopener">GitHub releases page</a>. The source for this release is on the <a href="${GITHUB}" rel="noopener">main repository</a>. The previous stable release, v1.1.0, remains available at its original tag and assets.</p>
    </div>
    <aside>
      <div class="card"><span class="badge accent">Latest</span><h3>Veyra ${VERSION}</h3><p>Browser WebAssembly, the official website and documentation, the interactive Playground, and package-discovery foundations.</p><a class="card-link" href="${RELEASE}" rel="noopener">Release page ↗</a><a class="card-link" href="/blog/v1-2-0.html">What's new in ${VERSION} →</a></div>
      <div class="card" style="margin-top:16px"><h3>Release assets</h3><p>CLI archives for six desktop targets, VS Code extension, and SHA-256 checksums are attached to each GitHub release.</p><a class="card-link" href="${RELEASE}" rel="noopener">Browse assets ↗</a></div>
    </aside>
  </div>
</div>`;
  write('downloads.html', layout({ title: 'Downloads', description: `Download Veyra ${VERSION} for Windows, Linux and macOS, plus the VS Code extension and checksums.`, canonicalPath: '/downloads.html', active: 'downloads', body }));
}

// ---------------------------------------------------------------- showcase
function buildShowcase() {
  const cards = showcases.map((item) => `<article class="card"><div class="card-top"><span class="badge">${escapeHtml(item.kind)}</span><span class="badge green">Verified</span></div><h3>${escapeHtml(item.title)}</h3><p>${escapeHtml(item.description)}</p><div>${item.tags.map((tag) => `<span class="badge">${escapeHtml(tag)}</span> `).join('')}</div><a class="card-link" href="${GITHUB}/blob/main/${item.path}" rel="noopener">View source in the repository ↗</a></article>`).join('');
  const body = `${pageHead('Showcase', 'Built with Veyra', 'Verified projects and examples that live in the Veyra repository. Nothing here is invented: every link opens source that ships with the compiler and is covered by the project build or tests.')}
<div class="container" style="padding:34px 0 64px">
  <div class="card-grid">${cards}</div>
  <div class="callout" style="margin-top:28px"><strong>Submit a project.</strong> Built something with Veyra? Open an issue or pull request in the <a href="${GITHUB}" rel="noopener">repository</a>. Community entries are added only after the source is public and the build is verified.</div>
  <div class="cta-band" style="margin-top:34px"><div><h2>Start your own.</h2><p>Try the language in your browser, then install the CLI and create a project in seconds.</p></div><div class="actions"><a class="btn btn-primary" href="/playground.html">Open Playground</a><a class="btn" href="/docs/browser-wasm.html">Publish for the browser</a></div></div>
</div>`;
  write('showcase.html', layout({ title: 'Showcase', description: 'Examples and projects built with Veyra and verified in the repository.', canonicalPath: '/showcase.html', active: 'showcase', body }));
}

// ---------------------------------------------------------------- packages
function buildPackages() {
  const list = packages.map((item) => `<div class="pkg"><div><h3>${escapeHtml(item.name)}</h3><p>${escapeHtml(item.description)}</p><div class="meta">${escapeHtml(item.meta)}</div></div><div class="actions"><a class="btn btn-small" href="${item.href}" rel="noopener">View package ↗</a></div></div>`).join('');
  const body = `${pageHead('Packages', 'Packages in Veyra', 'Veyra uses the NuGet ecosystem for dependencies today. This page explains what works now and what a first-party Veyra package directory still needs.')}
<div class="container" style="padding:34px 0 64px">
  <div class="two-col">
    <div class="prose">
      <h2 style="margin-top:0;padding-top:0;border-top:0">Dependencies today</h2>
      <p>Dependencies are declared in <code>veyra.toml</code>, restored with NuGet-compatible resolution, pinned in <code>veyra.lock.json</code>, and referenced by the compiler and language server. No separate Veyra registry is required.</p>
      ${codeBlock(`veyra add Raylib-cs
veyra search Raylib
veyra remove Raylib-cs
veyra restore`, { title: 'terminal', lang: 'bash', terminal: `Dependency "Raylib-cs" added to veyra.toml.\nRestored Raylib-cs 8.1.0.` })}
      <div class="callout"><strong>Package discovery, not publishing.</strong> <code>veyra search &lt;query&gt;</code> queries the NuGet package index and prints matching packages with versions and descriptions. Veyra 1.2 does not host or accept package publishing. A secure first-party registry needs accounts, verified ownership, immutable versions, signing and moderation before it can exist.</div>
      <h2>What a Veyra package directory needs next</h2>
      <ul>
        <li>Package search and descriptions across compatible .NET packages.</li>
        <li>Version and dependency metadata shown before restore.</li>
        <li>Documentation, source repository and license links.</li>
        <li>Target compatibility information, including when native assets block browser-wasm publishing.</li>
      </ul>
      <p>The compiler validates browser compatibility during <code>veyra publish --runtime browser-wasm</code>: packages that rely on unsupported native assets produce an actionable <code>VEY5444</code> error instead of a broken runtime.</p>
    </div>
    <aside>
      <h2 style="font-size:1.25rem;margin-bottom:14px">Indexed from NuGet</h2>
      <div class="pkg-list">${list}</div>
      <div class="card"><h3>Try package search</h3><p>Install the CLI, then search the NuGet index from your terminal.</p><pre style="margin:0;padding:12px;background:var(--panel-2);border:1px solid var(--line);border-radius:6px;font:12px/1.6 var(--mono);overflow:auto">veyra search Raylib</pre></div>
    </aside>
  </div>
</div>`;
  write('packages.html', layout({ title: 'Packages', description: 'How package discovery and dependencies work in Veyra 1.2, including veyra search and NuGet compatibility.', canonicalPath: '/packages.html', active: 'packages', body }));
}

// ---------------------------------------------------------------- blog
function buildBlog() {
  const cards = blogPosts.map((post) => `<a class="blog-card" href="/blog/${post.slug}.html"><span class="date">${escapeHtml(post.date)} · ${escapeHtml(post.kind)}</span><h2>${escapeHtml(post.title)}</h2><p>${escapeHtml(post.summary)}</p></a>`).join('');
  const indexBody = `${pageHead('Blog', 'Release announcements &amp; technical notes', 'Maintainable writing about Veyra releases, tutorials, development updates and technical articles. Posts are generated from structured content in the repository.')}
<div class="container" style="padding:34px 0 64px"><div class="blog-grid">${cards}</div></div>`;
  write('blog.html', layout({ title: 'Blog', description: 'Veyra release announcements, tutorials and technical articles.', canonicalPath: '/blog.html', active: 'blog', body: indexBody }));
  blogPosts.forEach((post) => {
    const body = `${pageHead(post.kind, escapeHtml(post.title), escapeHtml(post.summary))}
<div class="container docs-shell">
  <aside class="docs-sidebar"><nav class="docs-nav"><div class="docs-nav-group"><h3>Recent posts</h3>${blogPosts.map((entry) => `<a href="/blog/${entry.slug}.html"${entry.slug === post.slug ? ' aria-current="page"' : ''}>${escapeHtml(entry.title)}</a>`).join('')}</div></nav></aside>
  <article class="prose">
    <div class="article-meta">${escapeHtml(post.date)} · ${escapeHtml(post.author)} · ${escapeHtml(post.readingTime)}</div>
    ${post.html}
    <div class="doc-prevnext"><a href="/blog.html"><small>All posts</small>← Back to the blog</a><a href="/playground.html"><small>Try it</small>Open the Playground →</a></div>
  </article>
</div>`;
    write(`blog/${post.slug}.html`, layout({ title: post.title, description: post.summary, canonicalPath: `/blog/${post.slug}.html`, active: 'blog', body }));
  });
}

// ---------------------------------------------------------------- playground
function buildPlayground() {
  const body = `<div class="pg-main">
  <h1 class="sr-only">Veyra Playground</h1>
  <div class="pg-toolbar" role="toolbar" aria-label="Playground controls">
    <label for="pg-example">Example</label>
    <select id="pg-example" aria-label="Choose an example program"></select>
    <button type="button" class="btn btn-small pg-run" id="pg-run">▶ Run</button>
    <button type="button" class="btn btn-small pg-stop" id="pg-stop" disabled>■ Stop</button>
    <button type="button" class="btn btn-small" id="pg-clear">Clear output</button>
    <button type="button" class="btn btn-small" id="pg-reset">Reset</button>
    <button type="button" class="btn btn-small" id="pg-copy">Copy code</button>
    <button type="button" class="btn btn-small" id="pg-share">Share</button>
    <span class="spacer"></span>
    <span class="pg-layout-controls"><button type="button" class="btn btn-small" id="pg-layout" aria-pressed="false">Split</button><label for="pg-split" class="sr-only">Editor size</label><input id="pg-split" type="range" min="25" max="75" value="52" aria-label="Adjust editor pane size"></span>
  </div>
  <p class="small muted" id="pg-example-note" hidden style="margin:0;padding:7px 16px;border-bottom:1px solid var(--line);background:var(--panel-2)"></p>
  <div class="pg-workspace" id="pg-workspace">
    <section class="pg-pane" aria-label="Veyra code editor">
      <div class="pg-pane-head"><span>Editor · Veyra</span><span class="mono" id="pg-cursor">Ln 1, Col 1</span></div>
      <div class="pg-editor-host" id="pg-editor"></div>
    </section>
    <div class="pg-divider" aria-hidden="true"></div>
    <section class="pg-pane" aria-label="Program output">
      <div class="pg-pane-head"><span>Console</span><span class="mono" id="pg-timing"></span></div>
      <div class="pg-output-wrap">
        <pre class="pg-output" id="pg-output" aria-live="polite" tabindex="0"></pre>
        <form class="pg-input-form" id="pg-input-form" hidden autocomplete="off">
          <label for="pg-input-field" id="pg-input-prompt">Input:</label>
          <input id="pg-input-field" name="pg-input-field" type="text" spellcheck="false" autocomplete="off" aria-label="Program input">
          <button type="submit" class="btn btn-primary" id="pg-input-submit">Send</button>
        </form>
        <div class="pg-diagnostics" id="pg-diagnostics" aria-label="Compiler diagnostics"><h3>Diagnostics</h3><div id="pg-diag-list"></div></div>
      </div>
    </section>
  </div>
  <div class="pg-status">
    <span><span class="dot" id="pg-engine-dot"></span><span id="pg-engine-text">Loading Playground…</span></span>
    <span>Veyra ${VERSION} · real compiler + IR interpreter in WebAssembly</span>
    <span class="toast" id="pg-toast" role="status" aria-live="polite"></span>
  </div>
</div>`;
  write('playground.html', layout({ title: 'Playground', description: 'Write and run Veyra in your browser. The official Playground runs the real Veyra compiler and interpreter in WebAssembly.', canonicalPath: '/playground.html', active: 'playground', body, bodyClass: 'playground-body', scripts: ['/assets/playground.js'] }));
}

// ---------------------------------------------------------------- build
async function main() {
  fs.rmSync(dist, { recursive: true, force: true });
  fs.mkdirSync(dist, { recursive: true });
  await esbuild({ entryPoints: [path.join(here, 'src/playground-editor.js')], bundle: true, minify: true, format: 'esm', outfile: path.join(assetsDir, 'playground-editor.js'), logLevel: 'warning' });
  copyDir(assetsDir, path.join(dist, 'assets'));
  copyDir(publicDir, path.join(dist, 'assets'), (name) => name === 'site.js');
  fs.mkdirSync(path.join(dist, 'playground'), { recursive: true });
  fs.copyFileSync(path.join(publicDir, 'playground-worker.js'), path.join(dist, 'playground', 'playground-worker.js'));
  fs.copyFileSync(path.join(publicDir, 'playground.js'), path.join(dist, 'assets', 'playground.js'));
  const engineDir = process.env.VEYRA_ENGINE_DIR || path.join(here, '.engine', 'wwwroot');
  const framework = path.join(engineDir, '_framework');
  if (fs.existsSync(framework)) {
    copyDir(framework, path.join(dist, 'playground', 'engine', '_framework'), (name) => !name.endsWith('.br') && !name.endsWith('.gz'));
    console.log('Playground engine copied from', framework);
  } else {
    console.warn('WARNING: Playground engine not found at ' + framework + '. Run scripts/build-website.sh or set VEYRA_ENGINE_DIR.');
  }
  fs.writeFileSync(path.join(dist, 'assets', 'favicon.svg'), `<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 32 32"><rect width="32" height="32" rx="8" fill="#0c1015"/><path d="M8 9.5 16 24l8-14.5h-4.7L16 15.8 12.7 9.5H8Z" fill="#7dd3fc"/><circle cx="24.5" cy="8.5" r="2.4" fill="#6ee7b7"/></svg>`);
  fs.writeFileSync(path.join(dist, '404.html'), layout({ title: 'Page not found', description: 'The requested Veyra page was not found.', canonicalPath: '/404.html', body: `${pageHead('404', 'Page not found', 'That page does not exist. Try the documentation index, the Playground, or head back to the home page.')}<div class="container" style="padding:34px 0 64px"><div class="actions"><a class="btn btn-primary" href="/index.html">Home</a><a class="btn" href="/docs.html">Documentation</a><a class="btn" href="/playground.html">Playground</a></div></div>` }));
  buildHome(); buildLearn(); buildDocs(); buildDownloads(); buildShowcase(); buildPackages(); buildBlog(); buildPlayground();
  const files = [];
  (function walk(dir) { for (const entry of fs.readdirSync(dir, { withFileTypes: true })) { const p = path.join(dir, entry.name); if (entry.isDirectory()) walk(p); else files.push(path.relative(dist, p)); } })(dist);
  console.log(`Built ${files.filter(f => f.endsWith('.html')).length} pages and ${files.length} total files into ${dist}`);
}

main().catch((error) => { console.error(error); process.exit(1); });
