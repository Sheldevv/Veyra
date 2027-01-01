# Migrating from Veyra 1.0 to 1.1

Veyra 1.1 is a developer-experience and standard-library release. It keeps Veyra 1.0 project
sources, manifests, package workflows and generated applications compatible.

## Version changes

- CLI: `veyra 1.1.0`.
- Language server: `Veyra Language Server 1.1.0` in `initialize` `serverInfo` and
  `veyra lsp --version`.
- VS Code extension: `1.1.0`.
- Zed extension: `1.1.0`.
- Release artifacts use `1.1.0`; dependency versions were not changed.

No project manifest change is required. `[compiler] format_version = 1` remains current.

## New language feature: `using`

`using` is now a reserved keyword and a top-level directive:

```veyra
using System.IO
using System.IO as IO
using IO = System.IO
```

- `using Namespace` brings accessible Veyra and .NET namespace members into unqualified scope.
- `using Namespace as Alias` / `using Alias = Namespace` only creates an alias.
- `using std.<module>` brings standard-module functions/constants into unqualified scope.

Veyra 1.0 `import` directives keep working, including `import std` and unqualified type names
from `import Some.Namespace`. Explicit qualification (`System.Console.WriteLine`, `Api.Call`)
is unchanged. If an existing program used `using` as a variable, function, type or field name,
rename that identifier because `using` is now a keyword in all built-in profiles.

Ambiguous names introduced through `using` now produce `VEY3120` instead of a silent pick. See
[`using` directives](USING.md) for resolution rules and diagnostics.

## New standard library modules

The following opt-in modules are available in 1.1:

- `std.io`
- `std.text`
- `std.collections`
- `std.math`
- `std.time`
- `std.json`
- `std.env`

Import them explicitly (`import std.math`, `using std.math`, or `using std.math as m`). No
existing import was removed; `import std` keeps the 1.0 standard functions. Errors from these
modules throw catchable Veyra `Error` values. See the
[Standard Library reference](STANDARD_LIBRARY.md).

## Language server and editors

- Use `veyra lsp` to run the standalone server over stdio from any editor. Stdout is protocol
  only; stderr carries logs. See [Standalone LSP](LSP.md).
- `Veyra.LanguageServer` remains as a compatibility executable sharing the same implementation.
- The VS Code extension is version 1.1.0 and ships a shared framework-dependent language
  server; it needs the .NET 10 runtime (or newer). Reinstall the new `.vsix` to update.
- Zed support is new in 1.1 under `editors/zed`; see [Zed integration](ZED.md). It launches
  `veyra lsp` from the installed CLI.

## Cache and generated metadata

The compiler cache key and generated runtime dependency metadata now use 1.1.0. Existing
projects rebuild once after upgrading; no manual cleanup is needed (`veyra clean` is optional).
