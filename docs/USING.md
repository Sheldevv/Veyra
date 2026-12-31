# `using` directives in Veyra 1.1

`using` brings the accessible members of a namespace into the current file's unqualified
scope. It is a real compiler directive handled by the parser, semantic analyzer, type
resolver and code generator; it is not text substitution.

```veyra
import System
import System.IO

using System
using System.IO

fn main() {
    Console.WriteLine("Hello from Veyra!")
    text = File.ReadAllText("hello.txt")
}
```

Explicit qualification keeps working:

```veyra
System.Console.WriteLine("Still works!")
System.IO.File.WriteAllText("out.txt", "content")
```

## Syntax

Directives are only allowed at file top level (before declarations and statements). Anywhere
else reports `VEY2110`.

```veyra
using Namespace
using Namespace as Alias
using Alias = Namespace
using std.math
using std.math as math
```

`import` keeps its existing meaning (a namespace or module is available) and additionally
accepts `import Namespace as Alias` and `import std.<module> as Alias` for compatibility.
For backward compatibility with Veyra 1.0 programs, `import Some.Namespace` still permits
unqualified type names from that namespace, as it did before 1.1. `using` is the explicit,
collision-aware way to bring all accessible members into scope.

## Kinds of namespaces

- **Veyra namespaces** declared with `namespace A.B { ... }` in the current module or a local
  file import. Members are public/private functions, types and nested namespaces.
- **.NET namespaces** available through the loaded references and restored packages, such as
  `System`, `System.IO`, `System.Numerics` or `Raylib_cs`.
- **Standard library modules** (`std.io`, `std.text`, `std.collections`, `std.math`,
  `std.time`, `std.json`, `std.env`). `using std.math` makes `sqrt`, `clamp`, `pi`, etc.
  available unqualified. `import std.math` alone makes `std.math.sqrt` and, by short module
  name, `math.sqrt` available. `import std` keeps the Veyra 1.0 standard functions working.

## Examples

Veyra namespaces, aliases and nested namespaces:

```veyra
namespace Game.Core {
    public fn clampValue(value: int, min: int, max: int) -> int {
        if value < min { return min }
        if value > max { return max }
        return value
    }
}

namespace Game.Extras {
    public fn tag() -> string { return "extra" }
}

using Game.Core
using Game.Extras as Extras

fn main() {
    print(clampValue(15, 0, 10))     // 10
    print(Extras.tag())              // extra
    print(Game.Core.clampValue(-1, 0, 5)) // 0
}
```

.NET namespaces and static members:

```veyra
using System
using System.IO

fn main() {
    Console.WriteLine("dotnet")
    WriteLine("unqualified static member")
    path = "note.txt"
    File.WriteAllText(path, "saved")
    print(File.ReadAllText(path))
    File.Delete(path)
    print(Math.Sqrt(16.0)) // 4
}
```

Aliases are alias-only: `using System.IO as IO` does not also import `File` unqualified. Use
`IO.File.ReadAllText(...)` or add `using System.IO`.

## Resolution and precedence

1. Local variables, parameters and implicit `self` members.
2. Functions and types in the current namespace.
3. Members from `using` / `import` namespaces, including Veyra namespaces.
4. Global declarations, then `using` .NET namespaces and standard modules.
5. Fully qualified names are always accepted and unaffected by `using`.

Exact collisions between two `using` Veyra namespaces, two .NET namespaces, two standard
modules or two .NET types with the same simple name are not resolved silently. The compiler
reports `VEY3120` and requires a qualified name or an alias. A name that exists only as a
non-public member is not imported; using it reports `VEY3006`.

## Diagnostics

| Code | Meaning |
| --- | --- |
| `VEY2110` | `using`/`import` used inside a function or block instead of file top level. |
| `VEY3120` | Ambiguous type, function, constant or static member from multiple `using` scopes. Use a qualified name. |
| `VEY3121` | Namespace in a `using` directive was not found. Check the name and that packages are restored. |
| `VEY3122` | Duplicate alias: the alias already refers to a different namespace or module. |
| `VEY3123` | Unknown or unimported standard library module (for example `std.math` before importing it). |
| `VEY3006` | A private Veyra member was selected from another file. |

## Editor support

The language server completes keywords (`using`), declared and imported namespaces, common
.NET namespaces and standard library modules after `using ` or `import `. With
`using std.<module>`, module functions and constants complete unqualified. Diagnostics for
`using` are published like all other compiler diagnostics.
