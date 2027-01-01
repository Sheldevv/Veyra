# Veyra

Veyra is a general-purpose, statically typed programming language implemented in C#/.NET.
It has a real compiler pipeline: hand-written lexer, three profile-driven parser frontends,
a shared AST, semantic analysis and type checking, a canonical IR, C# code generation, and
compilation with Roslyn. Veyra programs compile to ordinary .NET executables.

```
Veyra source (.vey)
  → Lexer
  → Parser frontend (brace / layout / keyword) → AST
  → Semantic analysis + type checking
  → Canonical IR
  → C# code generation
  → Roslyn compile
  → .NET executable
```

Built with Veyra.

## What's new in Veyra 1.1

- **Standalone language server:** `veyra lsp [--stdio]` runs the existing LSP server over
  stdin/stdout from any editor and project directory. Stdout carries protocol messages only;
  logs and diagnostics are sent as LSP notifications (logs to stderr). See
  [docs/LSP.md](docs/LSP.md).
- **Dependency-aware IntelliSense:** the language server resolves NuGet packages from
  `veyra.toml` through the same restore and metadata pipeline as the compiler, reads restored
  compile assets from `obj/project.assets.json`, and includes transitive dependencies,
  target-framework/runtime asset selection and the NuGet global package cache. Completion,
  hover, signature help and diagnostics refresh after `veyra restore`, manifest edits,
  `obj/project.assets.json` or package asset changes without reopening files.
- **Zed support:** official extension source in [`editors/zed`](editors/zed) with a
  Tree-sitter grammar, highlighting, outline, brackets, indentation, folding and automatic
  `veyra lsp` startup. See [docs/ZED.md](docs/ZED.md).
- **`using` directives:** bring Veyra namespaces, .NET namespaces and standard modules into
  unqualified scope with aliases, visibility checks and ambiguity diagnostics. Existing
  `import` and fully qualified access keep working. See [docs/USING.md](docs/USING.md).
- **Standard library modules:** `std.io`, `std.text`, `std.collections`, `std.math`,
  `std.time`, `std.json` and `std.env` with documented, tested APIs and catchable `Error`
  handling. See [docs/STANDARD_LIBRARY.md](docs/STANDARD_LIBRARY.md).
- **Migration:** no breaking project changes; rename identifiers named `using` because it is
  now a reserved keyword. See [docs/MIGRATION_1.0_TO_1.1.md](docs/MIGRATION_1.0_TO_1.1.md).

## Installation

### Download a release

Download the archive for your platform from the GitHub Releases page:

| Platform | CLI archive | Executable |
| --- | --- | --- |
| Windows x64 | `veyra-1.1.0-win-x64.zip` | `veyra.exe` |
| Windows ARM64 | `veyra-1.1.0-win-arm64.zip` | `veyra.exe` |
| Linux x64 | `veyra-1.1.0-linux-x64.tar.gz` | `veyra` |
| Linux ARM64 | `veyra-1.1.0-linux-arm64.tar.gz` | `veyra` |
| macOS Intel | `veyra-1.1.0-osx-x64.tar.gz` | `veyra` |
| Apple Silicon | `veyra-1.1.0-osx-arm64.tar.gz` | `veyra` |

Extract the archive and put `veyra` (`veyra.exe` on Windows) and the included `Veyra.Runtime.dll`
sidecar in the same folder on `PATH`. Release CLI builds are self-contained, so they do not need
a separate .NET runtime installation. `Veyra.Runtime.dll` supplies the runtime metadata and
reference used when compiling your applications.

Verify downloads with `SHA256SUMS.txt` from the release page:

```bash
sha256sum -c SHA256SUMS.txt
```

```powershell
Get-FileHash .\veyra-1.1.0-win-x64.zip -Algorithm SHA256
```

### VS Code extension

Install the release extension:

```bash
code --install-extension veyra-language-1.1.0.vsix
```

The `.vsix` includes one shared, framework-dependent language server (`server/veyra.dll`)
that works on all six supported platforms. It needs the .NET 10 runtime (or newer) installed;
the extension detects it and reports an actionable error if it is missing. See
[VS Code integration](#vs-code-integration).

### Build from source

Requirements:

- .NET SDK 10.0 (the solution targets `net10.0`). Veyra can install and manage a private SDK
  with `veyra dotnet install`.
- Node.js/npm (only to build or package the VS Code extension).
- A C compiler (optional, for native C interop tests and Native AOT publishing).

```bash
dotnet build Veyra.sln
dotnet test Veyra.sln
```

The CLI assembly is named `veyra`. Build output also contains copies named `vyr` and `vey` for
the CLI aliases (same apphost, same `veyra.dll`).

```bash
dotnet run --project src/Veyra.Cli -- --version
# or use the built apphost:
src/Veyra.Cli/bin/Debug/net10.0/veyra new MyGame
cd MyGame && ../veyra run
```

### Building Veyra applications

To compile, run or publish Veyra applications, Veyra needs a .NET SDK 10.0. It uses `DOTNET_ROOT`,
`VEYRA_DOTNET`, a registered SDK from `veyra dotnet`, or `dotnet` on `PATH`. Run `veyra dotnet info`
to check the selected SDK. If no SDK is installed:

```bash
veyra dotnet install
```

## Supported platforms

- **CLI:** Windows x64, Windows ARM64, Linux x64, Linux ARM64, macOS x64 and macOS ARM64.
  All six are built from the same source by `scripts/package-release.sh`. Each archive contains
the self-contained `veyra` executable and its `Veyra.Runtime.dll` sidecar.
- **Published applications:** `win-x64`, `win-arm64`, `linux-x64`, `linux-arm64`, `osx-x64` and
  `osx-arm64` through `veyra publish --runtime all`.
- **Execution testing:** release automation and the test suite execute applications on the host
  platform. Other runtime targets are cross-published and inspected. Run published binaries on
  the target operating system to verify native execution.

## Quick start

```bash
veyra new MyGame
cd MyGame
veyra run
veyra build                         # build/debug/MyGame
veyra build --release               # build/release/MyGame
veyra publish --runtime all --single-file
veyra check
veyra transpile -o gen
veyra format --check
veyra clean
```

A new project contains:

```text
MyGame/
├── src/
│   └── main.vey
├── assets/                 # project assets (empty except .gitkeep)
├── veyra.toml
└── .gitignore
```

`veyra new <name>` uses the Default profile. Choose another profile with `--profile Python` or
`--profile Lua`, or run `veyra init` in an existing directory.

## Language basics

Default Veyra syntax:

```veyra
import std

const name: string = "Sheldi"
age: uint = 13
inferred = 67

fn greet(who: string) = print(`Hello, ${who}!`)

fn add(a: int, b: int) -> int {
    return a + b
}

class Animal(name: string) {
    health = 100

    fn speak() { print(`${self.name} makes a sound`) }
    fn damage(amount: int) { self.health -= amount }
}

class Dog(name: string) extends Animal(name) {
    override fn speak() { print(`${self.name} says Woof!`) }
}

dog = Dog("Rex")
dog.speak()
dog.damage(30)
print(dog.health)

struct Vector2 {
    x: float
    y: float
}

position: Vector2 = Vector2(10, 20)
print(position.x + position.y)

enum Status: byte {
    Pending = 0,
    Running = 1,
    Completed = 2
}

numbers: int[] = [6, 7]
numbers.add(10)
numbers.insert(0, 100)
holes: dynamic = [6, "7"]
holes.add("69")
const settings = { width: 1080, height: 720 }
unique = {6, 7}
fixedBytes: byte[3] = [67, 69, 255]
zeros: int[10]
empty: int[]

label = match 1 {
    1 => "one",
    _ => "other"
}

try {
    throw new Error("Something went wrong!")
} catch (Error error) {
    print(error.message)
} finally {
    print("Finished")
}
```

### Variables and types

- Mutable by default (`name: type = value`), immutable with `const`.
- Type annotations are optional when inference is possible; `const` requires an initializer.
- Bare `name = value` declares a variable when `name` is new, and assigns when it already
  resolves (local, parameter, field, global).
- Top-level variables are module globals (`__VeyraProgram` static fields). In executables their
  initializers run as statements in program order inside generated `Main`.

Primitives: `int`, `uint`, `long`, `ulong`, `short`, `ushort`, `byte`, `sbyte`, `float`,
`double`, `bool`, `char`, `string`, `void`, `dynamic`.

Collections map to distinct runtime types (never one `List<object>`):

| Veyra | Meaning | C# / runtime |
| --- | --- | --- |
| `T[]` | dynamic list | `VeyraList<T>` |
| `T[N]` | fixed array | `T[]` (length checked for literals; `T[N]` without initializer allocates N defaults) |
| `set[T]` | insertion-ordered set | `VeyraSet<T>` |
| `dict[T]` | string-keyed dictionary | `VeyraDict<T>` |
| `dynamic` | explicit dynamic value | `object` + runtime helpers |
| `(T1, T2) -> R` | function type | `Action` / `Func` |

`[1, "two"]` with no expected type is a list with dynamic element type (`VeyraDynamicList`).
`{6, 7}` is a set literal; `{ width: 1080 }` is a dictionary literal.

- Lists: `add`, `insert(index, item)`, `remove(item)`, `removeAt(index)`, `contains`, `indexOf`,
  `clear`, `length`, `forEach`, `map`, `filter`, `any`, `all`, `reduce(initial, callback)`.
- Sets: `add`, `remove`, `contains`, `clear`, `length`.
- Dictionaries: `get(key)`, `set(key, value)`, `contains(key)`, `remove(key)`, `clear()`,
  `keys()`, `values()`, `length`, plus index/member access (`settings["width"]`, `settings.width`).
- Fixed arrays: `length`, `contains`, `indexOf`, indexing.
- Dynamic values support indexing, `.length`, list methods, and operators through `VeyraRuntime`.

### Functions and control flow

- `fn name(params) = expression` or block bodies with `-> ReturnType` (optional; inferred when
  omitted). Function overloading on parameter types; `override fn` for class methods.
- Lambdas: `(x: int) => x * 2`, `x => x + 1`, block lambdas; closures capture outer locals.
- `print(...)` is a builtin. Standard functions (`sqrt`, `pow`, `abs`, `floor`, `ceil`, `round`,
  `min`, `max`, `parseInt`, `parseFloat`, `toString`, `readLine`, `readFile`, `writeFile`,
  `appendFile`, `fileExists`, `directoryExists`, `deleteFile`, `random`, `now`, `sleep`, `exit`,
  `panic`, `assert`) require `import std`. Veyra 1.1 adds opt-in modules `std.io`,
  `std.text`, `std.collections`, `std.math`, `std.time`, `std.json` and `std.env`; see
  [docs/STANDARD_LIBRARY.md](docs/STANDARD_LIBRARY.md).
- `if` / `else if` / `else` (parentheses optional), `while`, `loop` (with `break`/`continue`),
  `for (item in iterable)`, `switch` with `case` patterns and `default`, `match` expressions.
  `match` arms must be exhaustive. Literal, enum, external/native constant, wildcard and binding
  patterns are supported; constructor patterns are rejected with `VEY3065`.

### Classes, structs, enums and exceptions

- Classes have reference semantics, primary constructor parameters (`class Player(name: string)`),
  fields with initializers, methods, single inheritance with `extends Base(args)`, `self`, `super`.
- Structs have value semantics and compile to C# `record struct` with a full-field constructor.
  Struct field initializers act as defaults for omitted trailing constructor arguments.
- Enums have optional underlying integral types (`enum Status: byte { ... }`) and explicit values.
- `try` / `catch (Type name)` / `finally`, `throw new Error("message")`. Built-in exception types
  map to .NET exceptions (`Error` → `VeyraError`); custom exception classes can extend `Error`,
  and .NET exception types can be caught; `error.message` maps to `Message`.

### Visibility, local imports, namespaces and static members

- Each `.vey` file is a module. `import "utils.vey"` and `import "models/player.vey"` load
  another source file relative to the importing file, the project directory, or a configured
  source directory. Missing files report `VEY5206`; circular imports report `VEY5207`.
- Declarations are `internal` (visible project-wide) by default; `private` restricts access to
  the declaring source file (`VEY3006`); `public` exposes declarations to importers.
- `namespace A.B { ... }` blocks flatten declarations into a full name; namespaces can span
  files, are imported with `import A.B`, and can be referenced with qualified names.
- `using A.B` brings accessible functions and types from a Veyra or .NET namespace into
  unqualified scope. `using A.B as Alias` and `using Alias = A.B` create alias-only names;
  `using std.math` exposes standard module functions and constants. Ambiguous names report
  `VEY3120` instead of resolving silently. See [docs/USING.md](docs/USING.md).
- Classes and structs support `static` fields, `static const` fields and `static fn` methods,
  accessed through the type name (`MathUtils.PI`, `MathUtils.square(5)`). Instance members
  cannot be used as static members and vice versa (`VEY3082`).

### Dynamic operators, strings and comments

- Dynamic values support arithmetic, comparison, `+` string concatenation, bitwise
  `& | ^ << >> ~`, and all compound assignments (`+= -= *= /= %= &= |= ^= <<= >>=`) including
  through dynamic indexing. Invalid operand types raise a catchable runtime `Error`.
- Ordinary `"..."` strings with escapes, character literals `'a'`, single-line interpolated
  strings `` `Hello, ${name}!` ``, and `"""` multiline strings with indentation dedenting.
- Comments: `// ...`, `# ...`, `/* ... */`, and documentation comments `/** ... */`.

### Language profiles

Three built-in profiles share the same AST, semantics, IR, and code generator; only the parser
frontend and variable templates differ:

- **Default** — brace syntax, function keyword `fn`.
- **Python** — layout syntax (indentation), `def`, `except`, `raise`, `True/False/None`,
  word operators `and`/`or`/`not`, `elif`.
- **Lua** — keyword-delimited syntax (`function ... end`, `then`, `do`, `elseif`).

`.langdef` profiles can override `block_style`, variable templates, and keywords, and inherit
with `profile "Name" extends "Base" { ... }`. User profiles live in `~/.veyra/profiles`
(`VEYRA_HOME` overrides `~/.veyra`); project profiles live in `<project>/profiles`.

```bash
veyra profile list
veyra profile install Python          # installs a copy, does NOT select it
veyra profile create MyLang --extends Python
veyra profile use MyLang              # selects it in veyra.toml
```

## Project manifest (`veyra.toml`)

```toml
[project]
name = "MyGame"
version = "0.1.0"
entry = "src/main.vey"

[language]
profile = "Default"

[build]
target = "executable"        # or "library"
configuration = "Debug"      # or "Release"
sources = ["src"]

[dotnet]
target_framework = "net10.0"

[assets]
directories = ["assets"]     # contents copied to output root and embedded
files = ["extra/credits.txt"] # individual files keep project-relative paths

[publish]
runtime = "linux-x64"        # optional default; "all" expands to every supported runtime
self_contained = false

[compiler]
format_version = 1

[dependencies]
"Raylib-cs" = "8.1.0"

[packages]
local = "../pkgsrc"          # optional package source (directory or URL)
```

Unknown keys produce warnings; invalid values produce error diagnostics with file locations.

## Project assets

Veyra applications can include textures, sounds, fonts, data files and other assets. Configure
directories and/or individual files in `[assets]`:

```toml
[assets]
directories = ["assets"]
files = ["extra/credits.txt", "LICENSE.txt"]
```

Example project layout:

```text
MyGame/
├── src/
│   └── main.vey
├── assets/
│   ├── textures/
│   │   └── player.png
│   ├── sounds/
│   └── fonts/
├── extra/
│   └── credits.txt
├── veyra.toml
└── veyra.lock.json
```

Rules:

- **Directories** copy their contents to the output root, preserving relative paths. With
  `directories = ["assets"]`, `assets/textures/player.png` becomes `textures/player.png`.
- **Individual files** keep their path relative to the project directory. `extra/credits.txt`
  becomes `extra/credits.txt`.
- Assets are copied to `build/debug/`, `build/release/` and every `publish/` output, and are
  also embedded in the application assembly as manifest resources under `veyra.assets/<key>`.
- Source files (`.vey`), build outputs, package folders, caches and development artifacts
  (`bin`, `obj`, `build`, `publish`, `packages`, `.git`, `.veyra`, `node_modules`, hidden
  files, `*.pdb`, `*.tmp`, `veyra.toml`, `veyra.lock.json`) are skipped automatically.
- Missing or invalid paths fail with diagnostics: `VEY5450` missing directory, `VEY5451`
  missing file, `VEY5452` invalid/outside path, `VEY5453` duplicate destination, `VEY5454`
  wrong entry kind or source directory, `VEY5455` development artifact listed explicitly,
  `VEY5456` invalid manifest value.
- Compilation cache keys include asset content hashes, so changed assets rebuild the assembly.
  Unchanged assets are not rewritten on disk.

### Asset API

No import is needed for the built-in `Assets` API:

```veyra
import std

if Assets.exists("textures/player.png") {
    print("found")
}

# Read text directly from the embedded asset.
config = Assets.readText("extra/credits.txt")
print(config)

# Extract to a per-build temporary file and use the returned path with file-based APIs.
texturePath = Assets.load("textures/player.png")
print(readFile(texturePath))
```

| Function | Result | Use |
| --- | --- | --- |
| `Assets.exists(path)` | `bool` | Check whether an embedded asset exists. |
| `Assets.load(path)` | `string` | Extract the asset to a cache file and return its full path. Use with Raylib `LoadTexture`, sound loaders and other file APIs. |
| `Assets.readText(path)` | `string` | Read an embedded UTF-8 text asset. |
| `Assets.readBytes(path)` | `byte[]` | Read an embedded binary asset as bytes (available to C# and .NET interop consumers). |

`Assets.load` writes to the OS temp directory under `veyra-assets/<assembly-build-id>/<path>`.
Set `VEYRA_ASSET_CACHE` to use another cache root. Missing assets raise a catchable Veyra
`Error` with a clear message. Asset paths use `/` (or `\` on Windows) and cannot be absolute
or contain `..`.

### Assets in single-file executables

`veyra publish --single-file` embeds assets inside the assembly as real .NET manifest
resources; it does not rely on loose files next to the executable. `Assets.load` extracts the
resource at runtime when a native library needs a file path. This works on Windows, Linux and
macOS, including when the executable is moved away from the project directory.

## Package management

Dependencies are restored from sources in `[packages]` (local directories or the NuGet v3
flat-container API, default `https://api.nuget.org/v3-flatcontainer/`), extracted under
`packages/<id>/<version>/`, pinned in `veyra.lock.json` (resolved target framework, direct
constraints, resolved version, SHA-256 for downloaded `.nupkg` files, assembly paths and
native asset paths), and referenced during compilation and language-server analysis. Restore
writes `obj/project.assets.json` with the selected target-framework compile/native assets;
the compiler and LSP read restored compile assets from that file (including restored projects
without a Veyra lock file), honor the file's `packageFolders` entries (including project-local
package directories) and fall back to the lock when assets are not present. On Windows, the
LSP normalizes VS Code's encoded-drive file URIs (`file:///c%3A/...`) so the workspace root,
manifest, lock, assets and package paths resolve correctly. Restore
follows transitive dependencies from `.nuspec` dependency groups compatible with
`[dotnet] target_framework`, selects compile assets from `ref/` or `lib/` plus
runtime-specific managed assets under `runtimes/<rid>/lib/`, and falls back to the NuGet
global package cache (`NUGET_PACKAGES` or `~/.nuget/packages`) when a source is offline.
The LSP uses this same pipeline: opening a project restores missing packages, and snapshots
refresh when `veyra.toml`, `veyra.lock.json`, `obj/project.assets.json` or restored package
files change.

```bash
veyra add Raylib-cs               # add latest compatible version and restore
veyra add Raylib-cs@8.1.0         # pin a version
veyra restore                     # restore all dependencies from veyra.toml
veyra update [Package]            # update one or all dependencies
veyra remove Raylib-cs
```

Locked entries are reused on `restore`/`run` unless missing or unless `update` is requested.
Restored assemblies are copied next to built executables. Native assets under
`runtimes/<rid>/native/` (for example `libraylib.so`, `raylib.dll`, `libraylib.dylib`) are
copied for the host runtime on `build`/`run` and only for the selected `--runtime` on
`publish`, so Windows native libraries are never bundled into Linux builds or vice versa.

## C# and .NET interoperability

- `import System.IO` imports .NET namespaces and types, including restored package assemblies.
- `import "native_demo.h" @link("native_demo")` imports C headers from the project directory,
  `native/` or `include/`. C functions, enum constants, opaque native struct values, pointers,
  `const char*` ↔ `string`, and sequential struct layouts are supported. Functions become
  `DllImport` declarations with `CallingConvention.Cdecl` and `ExactSpelling = true`.
- External .NET APIs expose public static/instance methods, overloads, fields, properties,
  enum members, constants, constructors, nested types, and mutable struct fields/properties.
  External types with implicit conversion to `bool` (for example Raylib-cs `CBool`) or
  `operator true` work in conditions, `!`, `&&`, `||`, equality against `bool`, and when passed
  to `bool` parameters. Generated C# uses explicit casts such as `((bool)(expr))`.
- Unsupported interop forms report diagnostics; numbers, strings, objects and structs without
  boolean conversions are never treated as booleans (`VEY3004`, `VEY3079`, `VEY3080`).

See [Known limitations](#known-limitations-and-design-decisions) for current interop gaps.

## Raylib-cs integration

Create a project, add Raylib-cs 8.1.0 and add an asset:

```bash
veyra new MyGame
cd MyGame
veyra add Raylib-cs@8.1.0
mkdir -p assets/textures
# add assets/textures/player.png
```

`veyra new` already puts `[assets] directories = ["assets"]` in `veyra.toml`. Replace
`src/main.vey` with this complete example:

```veyra
import Raylib_cs
import System.Numerics

screenWidth = 960
screenHeight = 540

Raylib.InitWindow(screenWidth, screenHeight, "Veyra + Raylib-cs")
Raylib.SetTargetFPS(60)

player = Vector2(screenWidth / 2, screenHeight / 2)
texture = Raylib.LoadTexture(Assets.load("textures/player.png"))

while (!Raylib.WindowShouldClose()) {
    dt = Raylib.GetFrameTime()
    if (Raylib.IsKeyDown(KeyboardKey.W)) {
        player.Y -= 300.0 * dt
    }
    if (Raylib.IsKeyDown(KeyboardKey.S)) {
        player.Y += 300.0 * dt
    }
    if (Raylib.IsKeyDown(KeyboardKey.A)) {
        player.X -= 300.0 * dt
    }
    if (Raylib.IsKeyDown(KeyboardKey.D)) {
        player.X += 300.0 * dt
    }

    Raylib.BeginDrawing()
    Raylib.ClearBackground(Color.DarkBlue)
    Raylib.DrawTexture(texture, 20, 20, Color.White)
    Raylib.DrawCircleV(player, 20, Color.Violet)
    Raylib.DrawText("Built with Veyra!", 20, 20, 30, Color.White)
    Raylib.DrawFPS(20, 60)
    Raylib.EndDrawing()
}

Raylib.UnloadTexture(texture)
Raylib.CloseWindow()
```

Run and publish:

```bash
veyra run
veyra build --release
veyra publish --runtime win-x64 --single-file
veyra publish --runtime all --single-file
```

Raylib-cs 8.1.0 notes:

- `Color.Lavender` does not exist in that version. Use `Color.Violet`, `Color.DarkBlue`,
  `Color.White` or the public `Color(230, 230, 250)` constructor. Veyra reports `VEY3084` for
  a missing member.
- `Assets.load("textures/player.png")` extracts the embedded texture to a temporary file and
  returns a path that `Raylib.LoadTexture` accepts in normal, release and single-file builds.
- The sample compiles and builds to an executable with Raylib-cs 8.1.0 and its native library.
  A game window cannot open in headless CI environments without a display and X11 libraries;
  run `veyra run` on a desktop to verify the loop visually.

## Build configurations and incremental builds

- `veyra build` produces `build/debug/` (portable symbols, debug optimization).
- `veyra build --release` produces `build/release/` (optimized, no application PDB).
- Both produce a runnable apphost (`<name>` or `<name>.exe`), `<name>.dll`, `.deps.json`,
  `.runtimeconfig.json` and `Veyra.Runtime.dll`, plus configured assets and package native
  libraries. A library project produces a plain `.dll`.
- Failed builds remove stale output for that configuration.
- Incremental compilation caches generated C# and diagnostics under `obj/veyra-cache/`, keyed
  by content hashes of sources, `veyra.toml`, assets, profile/`.langdef` files, compiler/runtime
  version, references and configuration. `veyra run`, `check`, `build`, `publish` and
  `transpile` use the cache; `--verbose` prints checked/changed/reused counts. Corrupted cache
  entries are ignored and rebuilt; `veyra clean` removes `build/` and `obj/`.
- `veyra build -o <dir>` writes to a custom output directory.

## Publishing

`veyra publish` stages generated C# under `obj/publish/`, writes a `.csproj` with project
assets and package references, and runs `dotnet publish`.

```bash
veyra publish                                    # host/portable publish to publish/
veyra publish --runtime win-x64                  # publish/win-x64/
veyra publish --runtime linux-x64 --single-file
veyra publish --runtime all --single-file
veyra publish --runtime win-x64 --framework-dependent
veyra publish --runtime linux-x64 --aot
```

- `--runtime` accepts `win-x64`, `win-x86`, `win-arm64`, `linux-x64`, `linux-arm64`,
  `linux-arm`, `linux-musl-x64`, `linux-musl-arm64`, `osx-x64`, `osx-arm64`, or `all`.
  `all` expands to `win-x64`, `win-arm64`, `linux-x64`, `linux-arm64`, `osx-x64`, `osx-arm64`.
  Unsupported values fail with `VEY5442`.
- Output layout: `publish/<rid>/` for runtime-specific publishes, or `publish/` without a
  runtime. `-o <dir>` overrides the output for a single runtime; with `--runtime all`, each
  runtime goes into `<dir>/<rid>/`.
- Runtime-specific publishes are self-contained by default; use `--framework-dependent` (or
  `--self-contained=false`) for a runtime-dependent build. `--self-contained` forces a
  self-contained build.
- `--single-file` produces one application executable per runtime. Project assets are embedded
  in the assembly; package native libraries are bundled and extracted with the .NET single-file
  mechanism, so assets and native dependencies work without loose files. Existing unrelated
  files in an output directory are preserved.
- `--runtime all` publishes each runtime independently, compiles and restores dependencies
  once, continues after a failed target, prints a success/failure summary, and exits non-zero
  if any target fails. Each target uses only its own native package assets.
- `--aot` publishes with Native AOT (`PublishAot=true`) on a self-contained runtime. It needs
  the .NET Native AOT toolchain/runtime packs and a matching C compiler for the target OS; when
  publishing `--runtime all`, AOT succeeds only where the cross-target native toolchain is
  installed. Programs relying on runtime features unsupported by trimming/AOT are not
  guaranteed to publish.
- The framework-dependent apphost requires a compatible installed .NET runtime.

Release artifacts are built with `bash scripts/package-release.sh` and the GitHub Actions
workflow in `.github/workflows/release.yml`. See [docs/RELEASING.md](docs/RELEASING.md).

## VS Code integration

Install the release `.vsix`:

```bash
code --install-extension veyra-language-1.1.0.vsix
```

Then run `veyra setup vscode` in a project. It writes `.vscode/settings.json` (file
associations and indentation), `.vscode/tasks.json` (build, run, check and format tasks) and
`.vscode/extensions.json` (recommends `veyra.veyra-language`).

The extension provides syntax highlighting, snippets, live diagnostics, completion, hover, go
to definition, find references, rename, signature help, document symbols, formatting and
semantic tokens. The bundled language server resolves `veyra.toml` package dependencies
(including Raylib-cs and arbitrary NuGet packages, transitive packages and fully qualified
or `import`/`using` namespaces) automatically; after a restore or manifest edit, IntelliSense
refreshes without reopening the editor. Release packages share one framework-dependent language server
(`server/veyra.dll`, launched as `dotnet server/veyra.dll lsp --stdio`) across Windows, Linux
and macOS on x64 and ARM64, so no development checkout is required. Editor features need the
.NET 10 runtime (or newer); the extension detects it automatically, shows an actionable error
when it is missing or too old, and never falls back to an incompatible server.

Settings:

| Setting | Default | Description |
| --- | --- | --- |
| `veyra.server.path` | `""` | Custom `veyra.dll`, `Veyra.LanguageServer.dll`, or native server executable. |
| `veyra.dotnet.path` | `""` | Path to a .NET 10+ `dotnet` for the bundled/DLL server or CLI DLLs. |
| `veyra.cli.path` | `""` | Path to the `veyra` CLI executable or `veyra.dll`. |
| `veyra.trace.server` | `"off"` | LSP tracing (`off`, `messages`, `verbose`). |

See [editors/vscode/README.md](editors/vscode/README.md) for extension commands and packaging
details. `veyra setup zed` writes Zed file types and tasks.

## Standalone language server

`veyra lsp [--stdio]` starts the language server without an editor extension. It uses the same
implementation as the VS Code bundled server and the `Veyra.LanguageServer` compatibility
executable. It communicates with LSP JSON-RPC over stdin/stdout, writes protocol messages only
to stdout and logs to stderr, resolves `veyra.toml`, workspaces and package references, and
handles `initialize`, `shutdown`, `exit`, cancellation and document synchronization.

```bash
veyra lsp --stdio
veyra lsp --version             # Veyra Language Server 1.1.0
```

See [docs/LSP.md](docs/LSP.md) for capabilities, protocol errors and editor configuration.

## Zed integration

The official extension source is in [editors/zed](editors/zed) and follows Zed's extension
conventions: `extension.toml`, Rust glue using `zed_extension_api`, a Tree-sitter grammar and
`languages/veyra` configuration/highlight/outline/indent/bracket/fold queries. It launches
`veyra lsp` from `PATH` (or `lsp.veyra-lsp.binary.path` in Zed settings).

See [docs/ZED.md](docs/ZED.md) and [editors/zed/README.md](editors/zed/README.md) for
installation, grammar pin/registry notes and the validation limits.

## CLI reference

```text
veyra new <name> [--profile <p>]      veyra init [--profile <p>]
veyra run [file.vey] [-- args...]     veyra build [--release] [--verbose] [-o <dir>]
veyra check [file.vey]                veyra clean
veyra transpile [-o <file.cs|dir>]    veyra format [files...] [--check]
veyra add <Pkg[@ver]>                 veyra remove <Pkg>
veyra restore                         veyra update [Pkg]
veyra publish [--runtime <rid>|all] [--self-contained|--framework-dependent] [--single-file] [--aot] [--verbose] [-o <dir>]
veyra setup vscode | zed
veyra lsp [--stdio]                    veyra lsp --version | --help
veyra profile list|install|create|use
veyra dotnet install [version] | path [dir] | bin --file <p>|--folder <d> | remove [version] | list | info | use <version> | detect
```

- All project commands accept `--project <dir>`. `veyra help <command>` prints usage.
- Paths with spaces work in project directories, `-o` directories, `--project`, and package
  paths. PowerShell, bash and zsh use the same argument syntax.
- Exit codes: `0` success, `1` build/runtime/validation failure, `2` command-line usage error.
- Unknown commands/options and missing option values report `VEY5001`, `VEY5002` or `VEY5003`.
- `veyra run` finds the project, resolves dependencies and the profile, compiles to C#, builds
  with Roslyn, and executes the result. `-- <args>` are forwarded.
- `veyra check` runs lexer, parser and semantic analysis only, printing diagnostics as
  `file(line,col): severity CODE: message`.
- `veyra transpile` prints generated C# or writes it to a file/directory without compiling it.
- `veyra format` respects the active profile; `--check` exits non-zero when a file would change.
- `veyra add` errors leave `veyra.toml` unchanged (`VEY5412`). Missing packages report
  configured sources (`VEY5402`) and failed restores report the cause.
- A missing .NET SDK while building/publishing reports a hint to install .NET SDK 10.0, set
  `DOTNET_ROOT`, or run `veyra dotnet install`.

### .NET SDK management

Veyra keeps a registry of SDK installations in `$VEYRA_HOME/dotnet.json`:

- `dotnet install [version]` downloads the official `dotnet-install` script and installs a SDK
  into the managed root (default `$VEYRA_HOME/dotnet`, changeable with `dotnet path`).
- `dotnet bin --file <path>` / `--folder <dir>` registers an existing SDK as **external**.
- `dotnet remove [version]` removes only Veyra-managed installations and never removes external
  ones (it reports skipped externals).
- `dotnet use <version>` writes `global.json` (with `rollForward: latestFeature`).
- `dotnet list`, `dotnet info`, `dotnet detect` inspect registry and detected SDKs.
- Execution uses `VEYRA_DOTNET` if set, then a `global.json`-matching registered SDK, then a
  managed SDK, then a detected system SDK.
- `veyra dotnet install` needs network access to download the official install script; offline
  environments can register an existing SDK with `veyra dotnet bin`.

## Troubleshooting

- **`No veyra.toml found` (`VEY5200`)** — run the command inside a project or pass
  `--project <dir>`; create a project with `veyra new` or `veyra init`.
- **`The .NET SDK was not found` / `Cannot run dotnet build`** — install .NET SDK 10.0, set
  `DOTNET_ROOT`, or run `veyra dotnet install`. `veyra dotnet info` shows the selected host.
- **Package restore fails (`VEY5401`/`VEY5402`)** — check the package name/version, the
  `[packages]` sources, network access, or run `veyra restore` for details. The LSP also
  reports missing package references (`VEY5403`) and failed restores (`VEY5405`) as
  configuration diagnostics and logs dependency counts/errors to stderr with the `[veyra-lsp]`
  prefix. After fixing the source, run `veyra restore` or let the next request retry.
- **NuGet completion is missing in the editor (`Raylib_cs`, `Color.`, etc.)** — verify
  `veyra.toml` declares the dependency and `veyra restore` succeeds; check the `Veyra` output
  channel for `[veyra-lsp]` dependency log lines (startup version/executable/assembly hash,
  workspace root, manifest, target framework, restore status, resolved assembly names and
  paths, `obj/project.assets.json`, and Raylib/namespace discovery). The server restores
  unrestored projects once and observes `veyra.lock.json`, `obj/project.assets.json` and
  package changes automatically, including external NuGet restores and `veyra restore` runs.
  For explicit imports use `import Raylib_cs` or `using Raylib_cs`; fully qualified names such
  as `Raylib_cs.Color.White` and `Raylib.InitWindow(...)` work too. After installing an
  updated 1.1.0 VSIX over an existing 1.1.0 installation, reload the extension window; if the
  same diagnostics remain, uninstall/reinstall the extension or run
  `code --install-extension veyra-language-1.1.0.vsix --force`, clear a stale
  `veyra.server.path`/`VEYRA_SERVER_PATH`, and compare the logged bundled server hash. The
  extension now ignores implicit development build output beside the workspace.
- **Asset diagnostics (`VEY5450`–`VEY5456`)** — fix paths in `[assets]`; directories map their
  contents to the output root, files keep project-relative paths. Do not list source files or
  `src/` as assets.
- **Asset not found at runtime** — rebuild after changing `[assets]`; check the path key with
  `Assets.exists`. `Assets.load` extracts files under the temp directory (or `VEYRA_ASSET_CACHE`).
- **Publishing fails for one runtime (`VEY5441`)** — read the error output and the publish
  summary; with `--runtime all`, other targets still publish. AOT requires the matching native
  toolchain; cross-OS self-contained/single-file publishing may need runtime packs from NuGet.
- **Published app cannot find a native library** — ensure the package has the library under
  `runtimes/<rid>/native/`, run `veyra restore`, and check the output folder or use
  `--single-file` to bundle native dependencies.
- **Raylib `Color.Lavender` error (`VEY3084`)** — that member does not exist in Raylib-cs
  8.1.0; use `Color.Violet` or `Color(230, 230, 250)`.
- **Raylib window does not open in CI** — headless Linux environments need a display server
  and X11 libraries (`libX11`). The build succeeds; run the executable on a desktop.
- **VS Code extension cannot find the language server or .NET 10 runtime** — install the
  release `.vsix` and the .NET 10 runtime (or newer), or set `veyra.server.path` and
  `veyra.dotnet.path`; check the **Veyra** output channel. The extension reports the detected
  runtime and never falls back to an incompatible server. The extension watches
  `veyra.toml`, `veyra.lock.json` and `.vey` files, so dependency edits and restores trigger
  a fresh language-server snapshot.
- **`veyra format --check` fails** — run `veyra format` to rewrite files, then recheck.

## Repository layout

```text
src/Veyra.Core        SourceText, spans, tokens, AST, types, symbols, diagnostics, TOML manifest
src/Veyra.Lexer       Hand-written lexer + layout indentation preprocessor
src/Veyra.Profiles    LanguageProfile, .langdef parser, built-ins, ProfileRegistry
src/Veyra.Parser      ParserBase + BraceParser, LayoutParser, KeywordParser
src/Veyra.Semantics   Binder/type checker, .NET metadata resolver (Roslyn), native header checks
src/Veyra.Interop     C header parser and native type mapper
src/Veyra.IR          Canonical typed IR + lowering
src/Veyra.CodeGen     Structured C# writer, type/naming mapping, Roslyn compilation + executable writer
src/Veyra.Runtime     Collections, dynamic helpers, standard library, Assets runtime API
src/Veyra.Cli         CLI, compiler pipeline, asset/package management, SDK build/publish, cache, formatter
src/Veyra.Cli/LanguageServer  Shared LSP server (stdio JSON-RPC), used by 'veyra lsp'
src/Veyra.LanguageServer  Compatibility executable around the shared LSP server
editors/vscode        VS Code extension (grammar, snippets, language client, commands)
editors/zed           Zed extension (Rust glue, Tree-sitter grammar, language config/queries)
scripts               Release packaging script
docs                  Guides for using, std library, LSP, Zed, migration, releasing and release notes
tests/                xUnit tests: Lexer, Parser, Semantics, CodeGen, LanguageServer, Integration
```

The compiler architecture does not depend on brace syntax internally: profiles provide keyword
roles, variable templates and a block style; all frontends produce the same AST.

## Testing

`dotnet test Veyra.sln` runs:

- **Veyra.Lexer.Tests** — tokens, literals, escapes, comments, operators, layout indentation,
  diagnostics, source locations.
- **Veyra.Parser.Tests** — variables, functions, classes/inheritance/overrides, structs,
  enums, control flow, match, collections, imports, `using` directives/aliases/std imports,
  try/catch/throw, lambdas, Python and Lua profile syntax, error diagnostics.
- **Veyra.Semantics.Tests** — inference, type mismatches, undeclared names, const mutability,
  overloads, return inference, inheritance/override checks, structs, enums, collections,
  fixed arrays, match exhaustiveness, dynamic members, std imports, lambdas, native headers,
  layout profiles, argument errors.
- **Veyra.CodeGen.Tests** — generated structure, `Main` renaming, collection mappings, deferred
  globals, match IIFEs, lambdas/`foreach`, exceptions, structs, dynamic helpers, P/Invoke,
  interpolation, library output, Roslyn compilation.
- **Veyra.LanguageServer.Tests** — in-process LSP features, real stdio JSON-RPC tests, the
  standalone `veyra lsp` command, protocol errors, document sync, `using` diagnostics and
  `using`/std completion.
- **Veyra.Integration.Tests** — compiles and executes real programs and checks exact stdout:
  language features, standard library, .NET interop, native C libraries (when `gcc` is
  available), profiles, CLI commands, packages, cache behavior, external C# interop and
  Raylib-cs 8.1.0 sample build. Release-readiness tests cover asset discovery/validation,
  asset directory preservation, incremental asset changes, debug/release assets, embedded
  single-file asset access, multi-runtime single-file publishing, failure summaries,
  platform-specific package native assets, single-file native library loading, CLI validation,
  paths with spaces, and release packaging metadata. Veyra 1.1 tests cover `using` name
  resolution, ambiguity/visibility/aliases, .NET interop with `using`, every standard library
  module, error handling and 1.0 compatibility.

Release artifacts are further verified in this repository by running
`bash scripts/package-release.sh --version 1.1.0` and checking the generated archives, VSIX
contents and `SHA256SUMS.txt`.

## Known limitations and design decisions

- Algebraic enums with payload variants and constructor patterns are not implemented; enums
  remain integer-based (`VEY3065`).
- Native C structs: construction from Veyra, direct field read/write (`p.x`), callbacks, unions,
  bitfields and ownership tracking are not implemented (`VEY3105`). Native structs, pointers
  and `const char*` work through C functions with sequential layout in generated C#.
- Native AOT publishing is available with `veyra publish --aot` but is only verified on
  Linux x64 with simple programs; trimming/AOT compatibility of dynamic values, .NET interop
  and reflection is not guaranteed, and cross-OS AOT needs the matching native toolchain.
- `veyra publish` cross-OS self-contained/single-file builds need the matching .NET runtime
  packs from NuGet. Tests execute host-platform outputs and inspect cross-published binaries.
- Formatter is whitespace/indentation oriented for brace profiles and conservative for
  layout/keyword profiles; it does not reflow expressions or parameters. Multiline strings and
  backtick interpolated strings are preserved.
- Struct field initializers act as defaults for omitted trailing constructor arguments;
  classes do not get default primary-constructor arguments from field initializers.
- Custom project templates do not exist yet (`veyra new`/`init` choose built-in profiles).
- Generated C# comes from a structured code writer, not `SyntaxFactory` node construction.
- The cache stores generated C# and diagnostics keyed by content hashes; it does not persist
  lexer/parser objects or semantic models between processes.
- External .NET interop skips generic methods, `params` arrays, and methods with `ref`/`out`/`in`
  parameters, pointer parameters or function pointers. Generic external type arguments,
  external delegates/events and native AOT/trimming of arbitrary external libraries are not
  supported. Struct mutation through fields/properties requires a variable receiver.
- `Assets.readBytes` is available as a public runtime method for C#/.NET interop; Veyra code
  normally uses `Assets.exists`, `Assets.load` and `Assets.readText`.
- The Raylib-cs sample compiles to a runnable executable with its native library, but its
  graphical loop is not run in this headless environment (no display or X11 libraries).
- Release `.vsix` packaging, the extracted framework-dependent server, and runtime detection
  are tested directly; the VS Code extension was not activated inside a running VS Code
  desktop window in this environment.
- Zed: the extension manifest, configuration, Tree-sitter grammar (generated and compiled
  natively with `tree-sitter`) and queries were validated; the Rust/WASM extension was not
  compiled and the extension was not installed or run inside Zed because Rust and Zed are not
  available in this environment. `extension.toml` uses `rev = "main"` for the grammar until a
  full commit SHA is pinned before registry submission.
- `using` aliases are alias-only and do not also import unqualified members; legacy `import`
  keeps Veyra 1.0 unqualified type lookup for compatibility. Ambiguous `using` symbols report
  `VEY3120` rather than choosing silently.
- GitHub release creation needs a tag push and `contents: write` permission for the workflow
  token. The workflow never overwrites an existing release.
