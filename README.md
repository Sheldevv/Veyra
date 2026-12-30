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
  warning (`VEY3042`). Constructing a native struct from Veyra (`Point(3, 4)`), reading or writing
  native struct fields directly (`p.x`), unions, bitfields, callbacks, and ownership tracking
  are not implemented yet; pass struct values through C helper functions instead.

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
veyra publish [--runtime <rid>] [--self-contained] [-o <dir>]
veyra setup vscode | zed
veyra profile list|install|create|use
veyra dotnet install [version] | path [dir] | bin --file <p>|--folder <d> | remove [version] | list | info | use <version> | detect
```

- `veyra run` finds the project, reads `veyra.toml`, resolves dependencies and the profile,
  compiles to C#, builds with Roslyn, and executes the result. `-- <args>` are forwarded.
- `veyra build` writes `build/<configuration>/<name>.dll` with `.runtimeconfig.json` and
  `.deps.json` (or a plain library DLL for `target = "library"`).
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
downloaded `.nupkg` files, assembly paths), and referenced during compilation. Locked entries
are reused on `restore`/`run` unless missing or unless `update` is requested. Restored
assemblies are copied next to built executables.

### Publishing

`veyra publish` stages the generated C# in `obj/publish/<name>/`, writes a `.csproj`, and runs
`dotnet publish` with the manifest `.NET` target framework, optional `--runtime` and
`--self-contained`. Output goes to `publish/` (or `-o`). Native AOT is not implemented yet.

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
src/Veyra.Cli         CLI, compiler pipeline, formatter, package manager, dotnet manager, editor setup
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
- **Veyra.Integration.Tests** (22) — compiles and executes real programs and checks exact stdout:
  hello world, variables/functions, control flow, classes/inheritance/super, structs/enums/match,
  collections, lambdas/closures, exceptions/custom types, standard library, .NET interop with
  file I/O and caught .NET exceptions, native C shared library calls (when `gcc` is available),
  Python and Lua profile programs, unhandled exception exit codes, CLI commands (`new`, `init`,
  `check`, `build`, `transpile`, `format`, `clean`, `profile`, `setup`, `dotnet`, `add`/`restore`/
  `remove`), formatter preservation of multiline strings and interpolated braces, semantic
  version selection for packages, and diagnostics with source locations.

## Known limitations and design decisions

- Constructor/deconstruction patterns and algebraic enums are future work (`VEY3065`).
- No static class members yet; namespaces beyond `import` targets are not user-declared.
- Local `.vey` file imports are not supported; all `.vey` files under configured source
  directories are compiled together as one module, with the manifest `entry` first.
- Dynamic values do not support bitwise operators or compound assignment through dynamic
  indexing (diagnostic `VEY3080` / `VEY3111` / `VEY3112`).
- Struct field initializers are not supported as defaults in construction beyond type inference.
- The formatter is whitespace/indentation oriented for brace profiles and conservative for
  layout/keyword profiles; it does not reflow expressions. Multiline string bodies and
  backtick interpolated strings are never altered.
- Generated C# comes from a structured code writer, not `SyntaxFactory` node construction.
- Native C interop covers functions, enum constants, opaque struct values passed/returned via
  native calls, pointers as `IntPtr`, `char*` as `string`, and the C calling convention;
  constructing native structs or accessing their fields from Veyra, callbacks, unions,
  bitfields, and ownership tracking are future work. Variadic functions are skipped with
  `VEY3042`.
- `veyra dotnet install` needs network access to download the official install script; offline
  environments can register an existing SDK with `veyra dotnet bin`.
- Publishing supports runtime identifiers and self-contained/framework-dependent modes; Native
  AOT is not implemented yet.
- `veyra run` always compiles with Roslyn in-process; incremental compilation caching is not
  implemented beyond reusing restored packages from `veyra.lock.json`.
