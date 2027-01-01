export const VERSION = '1.2.1';

export const downloads = [
  { os: 'Windows x64', file: 'veyra-1.2.1-win-x64.zip', note: 'veyra.exe CLI, compiler and runtime (win-x64).' },
  { os: 'Windows ARM64', file: 'veyra-1.2.1-win-arm64.zip', note: 'veyra.exe CLI, compiler and runtime (win-arm64).' },
  { os: 'Linux x64', file: 'veyra-1.2.1-linux-x64.tar.gz', note: 'veyra CLI, compiler and runtime (linux-x64).' },
  { os: 'Linux ARM64', file: 'veyra-1.2.1-linux-arm64.tar.gz', note: 'veyra CLI, compiler and runtime (linux-arm64).' },
  { os: 'macOS Intel', file: 'veyra-1.2.1-osx-x64.tar.gz', note: 'veyra CLI, compiler and runtime (osx-x64).' },
  { os: 'macOS Apple Silicon', file: 'veyra-1.2.1-osx-arm64.tar.gz', note: 'veyra CLI, compiler and runtime (osx-arm64).' },
];

export const showcases = [
  {
    kind: 'Getting started',
    title: 'Hello, Veyra',
    description: 'A complete first program with typed functions, string formatting and console output. Used by the learning path and runnable with veyra run.',
    path: 'examples/hello/src/main.vey',
    tags: ['Language basics', 'Learn'],
  },
  {
    kind: 'Language tour',
    title: 'Collections & higher-order functions',
    description: 'Lists, sets, dictionaries, lambdas, filter/map/reduce and for-in loops in one runnable program.',
    path: 'examples/collections/src/main.vey',
    tags: ['Collections', 'Lambdas'],
  },
  {
    kind: 'Numbers',
    title: 'Numeric types & BBP Pi',
    description: 'System.Decimal, the tagged number type, mixed numeric arithmetic and a BBP Pi calculation with clear precision notes.',
    path: 'examples/bbp-pi/src/main.vey',
    tags: ['decimal', 'number', 'Math'],
  },
  {
    kind: 'Language expressiveness',
    title: 'Ranges, exponentiation & variadics',
    description: 'Native range loops, descending and stepped ranges, ** exponentiation and variadic functions using ...values and params arrays.',
    path: 'examples/variadics/src/main.vey',
    tags: ['Ranges', 'Exponentiation', 'Variadics'],
  },
  {
    kind: 'Interactive input',
    title: 'Cross-platform input',
    description: 'std.io.input() with string, generic and type-token forms. The same source works with veyra run on the desktop and in the browser Playground.',
    path: 'examples/interactive-input/src/main.vey',
    tags: ['std.io', 'Input', 'Playground'],
  },
  {
    kind: 'Browser WebAssembly',
    title: 'Browser Greeter',
    description: 'A Veyra browser-wasm project with an embedded text asset. Publish it with veyra publish --runtime browser-wasm and serve it locally.',
    path: 'examples/browser-greeter/src/main.vey',
    tags: ['browser-wasm', 'Assets'],
  },
  {
    kind: 'Editor tooling',
    title: 'Veyra for VS Code',
    description: 'The official VS Code extension source. It starts the standalone language server (veyra lsp) and enables completion suggestions for Veyra files.',
    path: 'editors/vscode/package.json',
    tags: ['LSP', 'VS Code'],
  },
];

export const packages = [
  {
    name: 'Raylib-cs',
    description: 'C# bindings for raylib used in Veyra desktop game tests. Contains native runtime assets for desktop platforms and a browser-wasm native archive; browser-wasm publishing reports VEY5444 for those native assets.',
    meta: 'NuGet · 8.1.0 verified in integration tests · runtimes/win-x64, linux-x64, osx-x64, browser-wasm native assets',
    href: 'https://www.nuget.org/packages/Raylib-cs',
  },
];
