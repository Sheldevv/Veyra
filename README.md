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

## Requirements

- .NET SDK 10.0 (the solution targets `net10.0`). Veyra can also install and manage a private SDK (`veyra dotnet`).
- A C compiler (optional, for native C interop tests).

## Build and test

```bash
dotnet build Veyra.sln
dotnet test Veyra.sln
```

The CLI assembly is named `veyra`. Build output also contains copies named `vyr` and `vey`
for the CLI aliases (same apphost, same `veyra.dll`).

```bash
dotnet run --project src/Veyra.Cli -- --version
# or use the built apphost:
src/Veyra.Cli/bin/Debug/net10.0/veyra new MyApp
cd MyApp && ../veyra run
```

## Quick start

```bash
veyra new Hello --profile Default   # or Python / Lua / a custom profile
cd Hello
veyra run
veyra build                         # build/debug/Hello.dll
veyra transpile -o gen              # writes gen/Hello.cs
veyra check
veyra format --check
veyra clean
```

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

## Language reference

### Variables

- Mutable by default (`name: type = value`), immutable with `const`.
- Type annotations are optional when inference is possible; `const` requires an initializer.
- Bare `name = value` declares a variable when `name` is new, and assigns when it already
  resolves (local, parameter, field, global).
- Top-level variables are module globals (`__VeyraProgram` static fields). In executables their
  initializers run as statements in program order inside generated `Main`, so side effects and
  dependency order between top-level statements are preserved.

### Types

Primitives: `int`, `uint`, `long`, `ulong`, `short`, `ushort`, `byte`, `sbyte`, `float`,
`double`, `bool`, `char`, `string`, `void`, `dynamic`.

Collections map to distinct runtime types (never one `List<object>`):

| Veyra | Meaning | C# / runtime |
| --- | --- | --- |
| `T[]` | dynamic list | `VeyraList<T>` |
| `T[N]` | fixed array | `T[]` (length checked at compile time for literals; `T[N]` without initializer allocates N defaults) |
| `set[T]` | insertion-ordered set | `VeyraSet<T>` |
| `dict[T]` | string-keyed dictionary | `VeyraDict<T>` |
| `dynamic` | explicit dynamic value | `object` + runtime helpers |
| `(T1, T2) -> R` | function type | `Action` / `Func` |

`[1, "two"]` with no expected type is a list with dynamic element type (`VeyraDynamicList`).
`{6, 7}` is a set literal; `{ width: 1080 }` is a dictionary literal.

List API: `add`, `insert(index, item)`, `remove(item)`, `removeAt(index)`, `contains`, `indexOf`,
`clear`, `length`, `forEach`, `map`, `filter`, `any`, `all`, `reduce(initial, callback)`.
Sets: `add`, `remove`, `contains`, `clear`, `length`. Dictionaries: `get(key)`, `set(key, value)`,
`contains(key)`, `remove(key)`, `clear()`, `keys()`, `values()`, `length`, plus index/member access
(`settings["width"]`, `settings.width`). Fixed arrays: `length`, `contains`, `indexOf`, indexing.
Dynamic values support indexing, `.length`, list methods, and operators through `VeyraRuntime`.

### Functions

- `fn name(params) = expression` or block bodies with `-> ReturnType` (optional; return type is
  inferred when omitted).
- Function overloading on parameter types; `override fn` for class methods.
- Lambdas: `(x: int) => x * 2`, `x => x + 1`, block lambdas; closures capture outer locals
  (hoisted toward function scope).
- `print(...)` is a builtin; standard functions (`sqrt`, `pow`, `abs`, `floor`, `ceil`, `round`,
  `min`, `max`, `parseInt`, `parseFloat`, `toString`, `readLine`, `readFile`, `writeFile`,
  `appendFile`, `fileExists`, `directoryExists`, `deleteFile`, `random`, `now`, `sleep`, `exit`,
  `panic`, `assert`) require `import std`.
- `round` uses .NET `Math.Round`, so midpoint values round to even (`round(2.5) == 2`).

### Control flow

`if` / `else if` / `else` (parentheses optional), `while`, `loop` (with `break`/`continue`),
`for (item in iterable)`, `switch` with `case` patterns and `default`, `match` expressions.
`match` arms must be exhaustive: enum subjects need all members or a wildcard/binding; other
subjects need a catch-all arm. `match` arms may all produce values or all produce no value.
Literal, enum, external/native constant, wildcard, and binding patterns are supported;
constructor/deconstruction patterns are rejected with a diagnostic (`VEY3065`).

### Visibility, local imports and modules

Each `.vey` file is a module. `import "utils.vey"` and `import "models/player.vey"` load
another source file relative to the importing file, the project directory, or a configured
source directory. Missing files report `VEY5206`; circular imports report `VEY5207`.
Declarations are `internal` (visible project-wide) by default; `private` restricts access to
the declaring source file (`VEY3006`); `public` exposes declarations to importers.

### Static members and namespaces

Classes and structs support `static` fields, `static const` fields and `static fn` methods,
accessed through the type name (`MathUtils.PI`, `MathUtils.square(5)`). Instance members
cannot be used as static members and vice versa (`VEY3082`). `namespace A.B { ... }` blocks
flatten declarations into a full name; namespaces can span files, are imported with
`import A.B`, and can be referenced with qualified names (`A.B.fn(...)`).

### Dynamic operators

Dynamic values support arithmetic, comparison, `+` string concatenation, bitwise
`& | ^ << >> ~`, and all compound assignments (`+= -= *= /= %= &= |= ^= <<= >>=`) including
through dynamic indexing. Indexed compound assignments and increments evaluate the target
and index once. Invalid operand types raise a catchable runtime `Error`.

### Classes, structs, enums

- Classes have reference semantics, primary constructor parameters (`class Player(name: string)`),
  fields with initializers, methods, single inheritance with `extends Base(args)`, `self`, `super`.
- Structs have value semantics and compile to C# `record struct` with a full-field constructor.
  All fields must be supplied to the constructor.
- Enums have optional underlying integral types (`enum Status: byte { ... }`) and explicit values.

### Exceptions

`try` / `catch (Type name)` / `finally`, `throw new Error("message")`. Built-in exception types
map to .NET exceptions (`Error` → `VeyraError`), custom exception classes can extend `Error`,
and .NET exception types (for example `FileNotFoundException`) can be caught; `error.message`
maps to `Message`.

### Strings and comments

Ordinary `"..."` strings with escapes, character literals `'a'`, and single-line interpolated
strings `` `Hello, ${name}!` ``. Multiline strings use `"""` as both opening and closing
delimiter: a newline directly after the opening delimiter is trimmed, backslash escapes are
processed, and the common leading indentation of all non-blank content lines is removed
(dedented). Comments: `// ...`, `# ...`, `/* ... */`, and documentation comments `/** ... */`
(kept as comment trivia for tooling). Comment syntax is not tied to a profile parser frontend.
The formatter preserves multiline string lines verbatim.

### Imports and interoperability

- `import std` — standard library.
- `import System.IO` — .NET namespaces and types, including restored package assemblies.
- `import "native_demo.h" @link("native_demo")` — C headers in the project directory, `native/`
  or `include/`. Supported: C functions, C enum constants, opaque native struct values passed
  to and returned from native calls, pointers, `const char*` ↔ `string`, and sequential ABI
  layout for struct declarations. Functions become `DllImport` declarations with
  `CallingConvention.Cdecl` and `ExactSpelling = true`. Variadic functions are skipped with a
  warning (`VEY3042`), and native struct construction belongs to a later milestone (see Known
  limitations).

#### External .NET APIs

Imported .NET namespaces and restored NuGet packages expose their public API directly:

- Call static and instance methods, including overloads (resolved by argument types with
  numeric widening, literal conversions and supported boolean conversions).
- Read and write public instance fields/properties and writable static fields/properties;
  read enum members and constants.
- Construct structs and classes with their public constructors and pass values to external
  methods. Mutable structs can be updated through fields/properties (`player.Y -= speed * dt`).
- Access nested types with dot syntax (`Outer.Inner(5)`).
- `System.Boolean` maps to Veyra `bool`. External types that define an implicit conversion to
  `bool` (for example Raylib-cs `CBool`) or `operator true` are boolean-like: they work in
  `if`/`while` conditions, with `!`, `&&`, `||`, equality against `bool`, and when passed to
  functions expecting `bool`. `bool` values pass to parameters whose external type has an
  implicit conversion from `bool`. Generated C# uses explicit conversions such as
  `((bool)(expr))`; `operator true` uses a conditional expression. Other numbers, strings,
  objects and structs without such operators are never treated as booleans (`VEY3004`,
  `VEY3079`, `VEY3080`).

Raylib-cs 8.1.0 example (the original `Color.Lavender` is not part of that API):

```veyra
import Raylib_cs
import System.Numerics

player = Vector2(640, 360)
while (!Raylib.WindowShouldClose()) {
    dt = Raylib.GetFrameTime()
    if (Raylib.IsKeyDown(KeyboardKey.D)) {
        player.X += 300.0 * dt
    }
    Raylib.BeginDrawing()
    Raylib.ClearBackground(Color.DarkBlue)
    Raylib.DrawCircleV(player, 20, Color.Violet)
    Raylib.EndDrawing()
}
```

In Raylib-cs 8.1.0 `Color` has static fields `DarkBlue`, `White`, `Violet`, `Purple`,
`SkyBlue` and others, but no `Lavender` (Veyra reports `VEY3084`). Use `Color.Violet` or
construct a color with the public `Color(230, 230, 250)` constructor. This sample was compiled
to C# and to a runnable executable with Raylib-cs 8.1.0; the window loop was not executed in
the test environment because it has no X11/graphical display.

## Language profiles

Three built-in profiles share the same AST, semantics, IR, and code generator; only the parser
frontend and variable templates differ:

- **Default** — brace syntax, function keyword `fn`.
- **Python** — layout syntax (indentation), `def`, `except`, `raise`, `True/False/None`,
  word operators `and`/`or`/`not`, `elif`.
- **Lua** — keyword-delimited syntax (`function ... end`, `then`, `do`, `elseif`).

`.langdef` profiles can override `block_style`, `variable.mutable` / `variable.immutable`
variable templates (`{name}`, `{:type}`, `{:type?}`, `{value}`, plus `scope { }` mappings) and
keywords, and inherit with `profile "Name" extends "Base" { ... }`. Function templates with
`{parameters}` are reserved in the template syntax but not implemented yet; invalid templates
produce `VEY41xx` diagnostics. Validation reports diagnostics
(`VEY41xx`). `Default` is reserved and cannot be overridden or installed.

```bash
veyra profile list
veyra profile install Python          # installs a copy, does NOT select it
veyra profile create MyLang --extends Python
veyra profile use MyLang              # selects it in veyra.toml
```

User profiles live in `~/.veyra/profiles` (`VEYRA_HOME` overrides `~/.veyra`); project profiles
live in `<project>/profiles`.

## Project manifest (`veyra.toml`)

```toml
[project]
name = "MyApp"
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

[publish]
runtime = "linux-x64"
self_contained = false

[compiler]
format_version = 1

[dependencies]
"Some.Package" = "1.0.0"

[packages]
local = "../pkgsrc"          # optional package source (directory or URL)
```

Unknown keys produce warnings; invalid values produce error diagnostics with file locations.

## CLI

```
veyra new <name> [--profile <p>]      veyra init [--profile <p>]
veyra run [file.vey] [-- args...]     veyra build [--release]
veyra check                           veyra clean
veyra transpile [-o <file.cs|dir>]    veyra format [files...] [--check]
veyra add <Pkg[@ver]>                 veyra remove <Pkg>
veyra restore                         veyra update [Pkg]
veyra publish [--runtime <rid>] [--self-contained|--framework-dependent] [--single-file] [--aot] [--verbose] [-o <dir>]
veyra setup vscode | zed
veyra profile list|install|create|use
veyra dotnet install [version] | path [dir] | bin --file <p>|--folder <d> | remove [version] | list | info | use <version> | detect
```

- `veyra run` finds the project, reads `veyra.toml`, resolves dependencies and the profile,
  compiles to C#, builds with Roslyn, and executes the result. `-- <args>` are forwarded.
- `veyra build` compiles through the .NET SDK into `build/debug/` or `build/release/` with a
  runnable apphost (`<name>` or `<name>.exe`), `<name>.dll`, `.deps.json`,
  `.runtimeconfig.json` and `Veyra.Runtime.dll` (or a plain library DLL for
  `target = "library"`). Debug builds keep portable symbols; Release builds optimize and omit
  application PDBs. Failed builds remove stale output for that configuration.
- Incremental compilation caches the generated C# and diagnostics under
  `obj/veyra-cache/` keyed by content hashes of sources, `veyra.toml`, profile/`.langdef`
  files, compiler/runtime version, references and configuration. `veyra run`, `check`,
  `build`, `build --release` and `transpile` use the cache automatically; `--verbose` prints
  checked/changed/reused file counts. Corrupted cache entries are ignored and rebuilt;
  `veyra clean` removes `build/` and `obj/`.
- `veyra check` runs lexer, parser and semantic analysis only, printing diagnostics as
  `file(line,col): severity CODE: message`.
- `veyra transpile` prints generated C# or writes it to a file/directory without compiling it.
- `veyra format` respects the active profile: brace profiles get normalized indentation
  (4 spaces) and whitespace; layout/keyword profiles preserve significant indentation and
  normalize line endings, trailing whitespace and blank lines. `--check` exits non-zero when a
  file would change.
- `veyra setup vscode` / `veyra setup zed` writes editor settings and build/run/check tasks.

### Packages

Dependencies are restored from sources in `[packages]` (local directories or the NuGet v3
flat-container API, default `https://api.nuget.org/v3-flatcontainer/`), extracted under
`packages/<id>/<version>/`, pinned in `veyra.lock.json` (resolved version, SHA-256 for
downloaded `.nupkg` files, assembly paths and native asset paths), and referenced during
compilation. Locked entries are reused on `restore`/`run` unless missing or unless `update` is
requested. Restored assemblies are copied next to built executables. Native assets under
`runtimes/<rid>/native/` (for example `libraylib.so` or `raylib.dll`) are copied for the host
runtime on `build`/`run` and for the selected `--runtime` on `publish`.

### Publishing

`veyra publish` stages the generated C# under `obj/publish/`, writes a `.csproj`, and runs
`dotnet publish` with the manifest `.NET` target framework.

- `--runtime` accepts the official RIDs `win-x64`, `win-x86`, `win-arm64`, `linux-x64`,
  `linux-arm64`, `linux-arm`, `linux-musl-x64`, `linux-musl-arm64`, `osx-x64` and `osx-arm64`;
  unsupported values fail with `VEY5442`.
- Output goes to `publish/<rid>/` when a runtime is selected, otherwise `publish/`, or to `-o`.
  Publishing never deletes unrelated files that already exist in the output directory.
- Runtime-specific publishes are self-contained by default; use `--framework-dependent` (or
  `--self-contained=false`) for a runtime-dependent build. `--self-contained` forces a
  self-contained build.
- `--single-file` produces one executable (self-contained or framework-dependent).
- `--aot` publishes with Native AOT (`PublishAot=true`) on a self-contained runtime. Verified
  on `linux-x64` with the default app template (native ELF executable, same output); it needs
  the .NET Native AOT toolchain/runtime packs and a C compiler, and programs that rely on
  runtime features unsupported by trimming/Native AOT are not guaranteed to publish.
- The framework-dependent apphost requires a compatible installed .NET runtime.

### .NET SDK management

Veyra keeps a registry of SDK installations in `$VEYRA_HOME/dotnet.json`:

- `dotnet install [version]` downloads the official `dotnet-install` script and installs an SDK
  into the managed root (default `$VEYRA_HOME/dotnet`, changeable with `dotnet path`).
- `dotnet bin --file <path>` / `--folder <dir>` registers an existing SDK as **external**.
- `dotnet remove [version]` removes only Veyra-managed installations and never removes external
  ones (it reports skipped externals).
- `dotnet use <version>` writes `global.json` (with `rollForward: latestFeature`).
- `dotnet list`, `dotnet info`, `dotnet detect` inspect registry and detected SDKs.
- Execution uses `VEYRA_DOTNET` if set, then a `global.json`-matching registered SDK, then a
  managed SDK, then a detected system SDK.

## Repository layout

```
src/Veyra.Core        SourceText, spans, tokens, AST, types, symbols, diagnostics, TOML manifest
src/Veyra.Lexer       Hand-written lexer + layout indentation preprocessor
src/Veyra.Profiles    LanguageProfile, .langdef parser, built-ins, ProfileRegistry
src/Veyra.Parser      ParserBase + BraceParser, LayoutParser, KeywordParser
src/Veyra.Semantics   Binder/type checker, .NET metadata resolver (Roslyn), native header checks
src/Veyra.Interop     C header parser and native type mapper
src/Veyra.IR          Canonical typed IR + lowering
src/Veyra.CodeGen     Structured C# writer, type/naming mapping, Roslyn compilation + executable writer
src/Veyra.Runtime     Collections, dynamic helpers, standard library
src/Veyra.Cli         CLI, compiler pipeline, SDK build/publish, cache, formatter, package manager
src/Veyra.LanguageServer  LSP server (JSON-RPC over stdio)
editors/vscode        VS Code extension (grammar, snippets, language client, commands)
tests/                xUnit tests: Lexer, Parser, Semantics, CodeGen, Integration
```

The compiler architecture does not depend on brace syntax internally: profiles provide keyword
roles, variable templates and a block style; all frontends produce the same AST.

## Testing

`dotnet test Veyra.sln` runs:

- **Veyra.Lexer.Tests** (9) — tokens, literals, escapes, comments, operators, layout indentation,
  diagnostics, source locations.
- **Veyra.Parser.Tests** (14) — variables, functions, classes/inheritance/overrides, structs,
  enums, control flow, match, collections (set vs dictionary), imports, try/catch/throw, lambdas,
  Python and Lua profile syntax, error diagnostics.
- **Veyra.Semantics.Tests** (21) — inference, type mismatch diagnostics, undeclared names, const
  mutability, overloads, return inference, inheritance/override checks, structs, enums, collection
  typing, fixed array sizes, match exhaustiveness, dynamic member restrictions, std imports,
  lambdas/closures, native headers, layout profile analysis, argument errors.
- **Veyra.CodeGen.Tests** (14) — generated structure, `Main` renaming, distinct collection
  mappings, deferred global initialization order, match IIFEs, lambdas/`foreach`, exceptions,
  structs, dynamic helpers, P/Invoke attributes, interpolation, library output, Roslyn compile
  success.
- **Veyra.LanguageServer.Tests** (14) — in-process LSP features and real stdio JSON-RPC tests
  (initialize, diagnostics with versions, incremental edits, completion, hover, definition,
  references, rename, signature help, document symbols, formatting, semantic tokens).
- **Veyra.Integration.Tests** (35) — compiles and executes real programs and checks exact stdout:
  hello world, variables/functions, control flow, classes/inheritance/super, structs/enums/match,
  collections, lambdas/closures, exceptions/custom types, standard library, .NET interop with
  file I/O and caught .NET exceptions, native C shared library calls (when `gcc` is available),
  Python and Lua profile programs, unhandled exception exit codes, CLI commands (`new`, `init`,
  `check`, `build`, `transpile`, `format`, `clean`, `profile`, `setup`, `dotnet`, `add`/`restore`/
  `remove`), formatter preservation of multiline strings and interpolated braces, semantic
  version selection for packages, and diagnostics with source locations. Milestone tests also
  cover local imports/visibility/module diagnostics, static members, namespaces, dynamic
  operators, struct field defaults, Debug/Release apphost builds, cache reuse/invalidation and
  corruption recovery, and cross-platform/framework-dependent/single-file publishing. External
  interop tests compile a C# fixture assembly and verify behavior end to end: bool-returning
  methods, implicit-bool/`operator true` values in conditions and operators, rejection of
  non-boolean external types, static fields/properties, enum members, struct construction and
  mutation, overloaded methods, nested types, generated C# with explicit conversions, package
  native asset copying, and a real Raylib-cs 8.1.0 sample build (when the package is available).

## Known limitations and design decisions

- Algebraic enums with payload variants and constructor/deconstruction patterns are not
  implemented yet. Enums remain integer-based and the unused `VEY3065` diagnostic still marks
  constructor patterns as unsupported. Exhaustiveness checking therefore covers only the
  existing value/simple pattern forms.
- Native C structs: construction from Veyra and direct field read/write (`p.x`), callbacks,
  unions, bitfields and ownership/lifetime tracking are not implemented; `VEY3105` reports
  attempted native struct construction. Native structs, pointers and `const char*` still work
  when passed through C functions, with sequential layout in generated C#.
- Native AOT publishing is available behind `veyra publish --aot` but only verified on
  `linux-x64` with the default program; trimming/AOT compatibility of dynamic values, .NET
  interop and reflection-based library use is not guaranteed, and cross-OS AOT publishing
  needs the matching native toolchain.
- `veyra publish` cross-OS self-contained/single-file/AOT builds require the matching .NET
  runtime packs to be downloadable from NuGet; tests execute linux-x64 outputs and only
  inspect the produced `win-x64` `.exe` apphost.
- The formatter remains whitespace/indentation oriented for brace profiles and conservative
  for layout/keyword profiles; it does not reflow long expressions or parameters. Multiline
  string bodies and backtick interpolated strings are never altered.
- Struct field initializers now act as defaults for omitted trailing constructor arguments;
  classes do not yet get default primary-constructor arguments from field initializers.
- Custom project templates do not exist yet (`veyra new`/`init` only choose built-in profiles);
  `veyra update` updates package dependencies and is covered by local package tests.
- Generated C# comes from a structured code writer, not `SyntaxFactory` node construction.
- The cache stores generated C# and diagnostics keyed by full-input content hashes; it does
  not persist lexer/parser objects or semantic models between processes.
- External .NET interop skips generic methods, `params` arrays, and methods with `ref`/`out`/`in`
  parameters, pointer parameters or function pointers. Generic external type arguments,
  external delegates/events and native AOT/trimming of arbitrary external libraries are not
  supported. Struct mutation through fields/properties requires a variable receiver (C# value
  semantics; a temporary copy cannot be mutated).
- The Raylib-cs 8.1.0 sample compiles to a runnable executable and includes the package native
  library, but its graphical loop was not run here because the environment has no display or
  X11 libraries. Raylib-cs 8.1.0 has no `Color.Lavender` member; use `Color.Violet` or the
  `Color(int, int, int)` constructor.
- The VS Code extension was compiled and packaged as a VSIX, and its language server was
  tested over stdio; it was not activated inside a running VS Code window in this environment.
- `veyra dotnet install` needs network access to download the official install script; offline
  environments can register an existing SDK with `veyra dotnet bin`.
