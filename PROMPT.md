# FreeBuff Development Prompt — Build Veyra

You are tasked with designing and implementing **Veyra**, a new general-purpose programming language, its compiler, runtime, CLI, and development ecosystem.

This is a serious language-engineering project. Do not build a toy transpiler, a syntax demo, or a collection of regex replacements. Build a maintainable, extensible compiler with a proper architecture, comprehensive tests, and a clear path toward a production-quality programming language.

Your job is to turn this language specification into a working implementation.

# 1. Language Identity

**Name:** Veyra  
**Official CLI:** `veyra`  
**CLI aliases:** `vyr`, `vey`  
**Source extension:** `.vey`  
**Profile extension:** `.langdef`  
**Compiler implementation language:** C#  
**Compilation target:** C# / .NET

Veyra's philosophy:

- Python's approachability.
- C#'s ecosystem and developer experience.
- Strong static typing and automatic type inference.
- Native C interoperability.
- Extensive customization through language profiles.
- Professional tooling without unnecessary complexity.

The language should be suitable for console applications, desktop applications, games, libraries, GUI applications, developer tools, and general-purpose software.

The ultimate developer experience should make people proud to say:

**"Built with Veyra."**

# 2. Mandatory Engineering Principles

These requirements are extremely important.

1. Write the compiler in C#.
2. Generate actual C# source code.
3. Use the .NET SDK and Roslyn for C# compilation.
4. Implement a real lexer and parser.
5. Use an AST and a canonical intermediate representation.
6. Implement semantic analysis and static type checking.
7. Never implement the compiler using regex-based source transformations.
8. Keep syntax parsing independent of semantic analysis and code generation.
9. Produce readable generated C#.
10. Provide accurate diagnostics with original Veyra source locations.
11. Test every implemented language feature.
12. Keep the project modular and maintainable.
13. Do not claim a feature works until it has been implemented and tested.
14. Do not replace working components with mock implementations just to make a milestone appear complete.

Prefer straightforward, well-engineered solutions over unnecessary abstractions.

# 3. Compiler Architecture

Build a modular .NET solution.

Suggested structure:

Veyra/
├── Veyra.sln
├── src/
│   ├── Veyra.Core/
│   │   ├── Diagnostics/
│   │   ├── Syntax/
│   │   ├── Types/
│   │   ├── Symbols/
│   │   └── Configuration/
│   ├── Veyra.Lexer/
│   ├── Veyra.Parser/
│   ├── Veyra.Semantics/
│   ├── Veyra.IR/
│   ├── Veyra.Profiles/
│   ├── Veyra.CodeGen.CSharp/
│   ├── Veyra.Runtime/
│   ├── Veyra.Interop/
│   ├── Veyra.Packages/
│   └── Veyra.CLI/
├── tests/
│   ├── Veyra.Lexer.Tests/
│   ├── Veyra.Parser.Tests/
│   ├── Veyra.Semantics.Tests/
│   ├── Veyra.CodeGen.Tests/
│   └── Veyra.Integration.Tests/
└── README.md

You may adjust this organization when there is a clear architectural reason.

Compiler pipeline:

Source Code
→ Lexer
→ Parser
→ AST
→ Semantic Analysis
→ Type Checking
→ Canonical IR
→ C# Code Generation
→ Roslyn / .NET SDK
→ Executable

Use Roslyn syntax trees or another robust structured C# generation approach rather than relying on fragile string concatenation.

The compiler must not depend on the default brace syntax internally.

# 4. Default Veyra Syntax

The default language profile uses brace syntax.

Variables:

```veyra
const name: string = "Sheldi"

age: uint = 13

inferred = 67
```

Rules:

- Variables are mutable by default.
- `const` creates an immutable binding.
- Type annotations are optional when inference is possible.
- Static typing is the default.
- Dynamic typing may be supported explicitly.

Functions:

```veyra
fn greet(name: string) = print(`Hello, ${name}!`)

fn add(a: int, b: int) -> int {
    return a + b
}
```

Function requirements:

- Expression-bodied functions using `=`.
- Block-bodied functions using `{}`.
- Return type inference.
- Function overloading.
- Function overriding with `override fn`.
- Lambda expressions using `=>`.

Conditions:

```veyra
if age >= 60 {
    print("Senior")
} else if age >= 18 {
    print("Adult")
} else {
    print("Underage")
}
```

Parentheses around conditions should be optional when parsing is unambiguous.

Loops:

```veyra
loop print("Forever!")

loop {
    print("Forever!")
}

while health > 0 {
    health--
}

for (player in players) {
    player.update()
}
```

Support both single-line and block bodies where the grammar permits them.

Classes:

```veyra
class Player(name: string) {
    health = 100

    fn damage(amount: uint) {
        self.health -= amount
    }
}
```

Inheritance and overriding:

```veyra
class Dog extends Animal {
    override fn speak() {
        print("Woof!")
    }
}
```

Structs:

```veyra
struct Vector2 {
    x: float
    y: float
}

position: Vector2 = Vector2(10, 20)
```

Structs should have value semantics, while classes should have reference semantics.

Enums:

```veyra
enum Direction {
    North,
    South,
    East,
    West
}
```

Explicit enum types:

```veyra
enum Status: byte {
    Pending = 0,
    Running = 1,
    Completed = 2
}
```

# 5. Collections

Implement the following collection syntax.

Dynamic typed lists:

```veyra
numbers: int[] = [6, 7]
```

Heterogeneous collections:

```veyra
dynamic = [6, "7"]
dynamic.add("69")
```

Dictionary / JSON-like object literals:

```veyra
const settings = {
    width: 1080,
    height: 720
}
```

Sets:

```veyra
set = {6, 7}
```

Fixed-size arrays:

```veyra
fixed: byte[3] = [67, 69, 255]
```

Preallocated arrays:

```veyra
zeros: int[10]
```

Empty typed lists:

```veyra
empty: int[]
```

Collection API:

```veyra
numbers.add(10)
numbers.insert(0, 100)

numbers.remove(7)
numbers.removeAt(0)

numbers.contains(10)
numbers.indexOf(10)
numbers.clear()

length = numbers.length
```

Important semantic distinctions:

- `int[]` represents a dynamic-size typed list.
- `int[10]` represents a fixed-size array of ten elements.
- `[6, "7"]` is a heterogeneous collection when its inferred type permits it.
- `{6, 7}` is a set.
- `{width: 1080}` is a dictionary/object literal.

Do not leave the distinction between sets and objects ambiguous in the parser.

Implement proper collection types and semantics. Do not simply map every collection to `List<object>`.

# 6. Control Flow and Pattern Matching

Implement:

- `if`
- `else if`
- `else`
- `loop`
- `while`
- `for`
- `switch`
- `match`

Switch example:

```veyra
switch direction {
    case North:
        move(0, -1)
    case South:
        move(0, 1)
    default:
        print("Other direction")
}
```

Pattern matching:

```veyra
match result {
    Success(value) => print(value),
    Error(message) => print(message)
}
```

`match` should eventually support expression results and exhaustive checking.

Treat algebraic enums and advanced pattern matching as later milestones if necessary.

# 7. Exceptions

Implement:

```veyra
try {
    loadFile("config.json")
} catch (FileNotFoundError error) {
    print(error.message)
} finally {
    print("Finished")
}
```

Throwing:

```veyra
throw new Error("Something went wrong!")
```

Support custom exception types and interoperability with .NET exceptions.

# 8. Strings and Comments

Ordinary strings:

```veyra
name = "Sheldi"
```

Interpolated strings:

```veyra
print(`Hello, ${name}!`)
```

Support:

- Escape sequences.
- String interpolation.
- Multiline strings, with clearly specified syntax.

Comments:

```veyra
# Python-style single-line comment

// C-style single-line comment

/*
    C-style multiline comment
*/

/*
    Documentation comments may use
    a dedicated documentation syntax.
*/
```

Also investigate Python-style triple-quoted documentation comments.

Avoid confusing multiline strings with documentation comments.

# 9. Imports and Interoperability

Veyra must have three important import capabilities.

Standard library:

```veyra
import std
```

.NET namespaces:

```veyra
import System.IO
```

Native C:

```veyra
import "raylib.h" @link("raylib")
```

## .NET interoperability

The goal is to make existing .NET APIs accessible naturally.

Support importing .NET namespaces and referencing existing .NET assemblies and NuGet packages.

## Native C interoperability

Design the architecture to eventually support:

- C headers.
- C functions.
- C structs.
- C enums.
- Native pointers.
- Native libraries.
- Callbacks.
- Calling conventions.
- Struct ABI layouts.
- Memory ownership and marshalling.

Use appropriate .NET interop mechanisms such as LibraryImport, P/Invoke, and function pointers where applicable.

Do not pretend managed and native types are automatically interchangeable.

Native C interoperability can be implemented after the initial compiler works, but design the architecture with it in mind.

# 10. Language Profiles

One of Veyra's defining features is its customizable syntax system.

Users should eventually be able to create their own programming language dialects using `.langdef` files.

Three built-in profiles:

- Default: brace syntax.
- Python: indentation-based syntax.
- Lua/Luau: keyword-based syntax.

Example profile:

```text
profile "Python" {
    syntax {
        block_style = "layout"

        variable {
            mutable = "{name} {:type?} = {value}"
            immutable = "{name} {:type?} = {value}"
        }
    }
}
```

JavaScript-like profile:

```text
profile "JavaScript" {
    syntax {
        block_style = "brace"

        variable {
            mutable = [
                "let {name} = {value}",
                "var {name} = {value}"
            ]

            immutable = "const {name} = {value}"

            scope {
                "let" = "block"
                "var" = "function"
            }
        }
    }
}
```

Profile inheritance:

```text
profile "MyPython" extends "Python" {
    syntax {
        variable {
            immutable = "constant {name} = {value}"
        }
    }
}
```

Placeholder syntax:

- `{name}` = identifier.
- `{:type}` = required type.
- `{:type?}` = optional type.
- `{value}` = expression.
- `{parameters}` = parameter sequence.

The profile system must eventually support syntax, grammar, formatting, and controlled compiler extensions.

Architecture requirements:

- Multiple parser frontends.
- Shared canonical AST/IR.
- Shared semantic analysis wherever semantics are equivalent.
- Profile inheritance.
- Validation of profile files.
- Useful diagnostics for invalid profiles.
- A secure and versioned extension mechanism.

Do not attempt to implement arbitrary user-defined compiler behavior through unsafe evaluation of profile files.

Start with declarative profiles. Extend them gradually.

# 11. CLI

The CLI is a first-class part of Veyra.

Official command: `veyra`

Aliases: `vyr`, `vey`

## Project management

```bash
veyra new MyProject
veyra init
```

## Development

```bash
veyra run
veyra build
veyra check
veyra clean

veyra setup vscode
veyra setup zed
```

`veyra run` must:

1. Find the project.
2. Read its configuration.
3. Resolve dependencies and profiles.
4. Compile Veyra source into C#.
5. Build the generated C# using the .NET SDK.
6. Execute the application.

Implement incremental compilation and caching when practical.

`veyra check` should perform diagnostics without requiring execution.

`veyra build` should produce a build artifact.

## Compilation

```bash
veyra transpile
```

Generate C# without requiring the resulting program to execute.

Allow inspection and preservation of generated source.

## Formatting

```bash
veyra format
veyra format --check
```

The formatter must respect the active language profile.

## Package management

```bash
veyra add SomePackage
veyra remove SomePackage
veyra restore
veyra update
```

Design for dependency versioning, reproducible restores, and NuGet ecosystem integration.

## Language profiles

```bash
veyra profile list
veyra profile install Python
veyra profile create MyLanguage
veyra profile use Python
```

Installing a profile must not automatically select it.

## Publishing

```bash
veyra publish
```

Eventually expose .NET publishing features such as:

- Runtime identifiers.
- Self-contained publishing.
- Framework-dependent publishing.
- Native AOT where supported.

## .NET management

```bash
veyra dotnet install
veyra dotnet install 10.0

veyra dotnet path ~/dotnet

veyra dotnet bin --file ~/dotnet/bin/dotnet
veyra dotnet bin --folder ~/dotnet/bin

veyra dotnet remove
veyra dotnet remove 10.0
```

Also plan:

```bash
veyra dotnet list
veyra dotnet info
veyra dotnet use 10.0
veyra dotnet detect
```

Important: distinguish Veyra-managed SDK installations from system-managed and user-managed installations. Never silently uninstall an external SDK.

# 12. Project Manifest

Use `veyra.toml` as the project configuration format.

A proposed initial example:

```toml
[project]
name = "MyProject"
version = "0.1.0"

[language]
profile = "Default"

[build]
target = "executable"
configuration = "Debug"

[dotnet]
target_framework = "net10.0"
```

This is an initial proposal. Design a proper schema and validate it.

The manifest should eventually support:

- Project metadata.
- Source directories.
- Entry points.
- Dependencies.
- Language profiles.
- Target frameworks.
- Build configurations.
- Compiler settings.
- Publishing settings.

# 13. Testing Requirements

Testing is mandatory.

Create automated tests for:

## Lexer
- Keywords.
- Identifiers.
- Literals.
- Operators.
- Comments.
- Interpolated strings.
- Invalid characters.
- Source locations.

## Parser
- Variables.
- Functions.
- Classes.
- Structs.
- Enums.
- Collections.
- Control flow.
- Expressions.
- Error recovery.

## Semantics
- Type inference.
- Type checking.
- Scopes.
- Mutability.
- Function overloads.
- Inheritance.
- Invalid assignments.
- Collection typing.

## Code generation
- Correct C# output.
- Valid generated syntax.
- Correct type mappings.
- Correct control flow.
- Correct collection behavior.

## Integration
- Compile a Veyra project.
- Run the resulting executable.
- Verify its output.
- Test project configuration.
- Test CLI commands.

Every new feature must have tests.

# 14. Development Milestones

Do not attempt to implement the entire language in one enormous untested batch.

Build complete vertical slices.

## M0 — Repository and compiler foundation

- Inspect the existing workspace.
- Establish the .NET solution.
- Create compiler projects.
- Set up automated testing.
- Implement diagnostics and source locations.
- Implement lexer and basic parser infrastructure.
- Establish AST and IR architecture.

## M1 — First working Veyra program

The following must compile and execute:

```veyra
print("Hello, world!")
```

The compiler must generate valid C# and produce a working executable.

Also implement:

- Variables.
- Primitive types.
- Expressions.
- Arithmetic.
- Function calls.
- Return statements.
- Basic type inference.

## M2 — Core language

- Functions.
- Conditions.
- Loops.
- Strings.
- Interpolation.
- Comments.
- Static type checking.
- Scope management.

## M3 — Collections

- Lists.
- Fixed-size arrays.
- Dictionaries.
- Sets.
- Collection methods.
- Collection typing.

## M4 — Object model

- Classes.
- Constructors.
- Structs.
- Enums.
- Inheritance.
- Overloading.
- Overriding.

## M5 — Runtime and errors

- Exceptions.
- Standard library foundation.
- Runtime helpers.
- .NET interoperability.

## M6 — CLI and project system

- Project creation.
- Project manifests.
- Run/build/check/transpile.
- Formatting.
- .NET SDK detection and management.

## M7 — Language profiles

- Brace parser.
- Layout parser.
- Keyword parser.
- `.langdef` parser.
- Profile validation.
- Profile inheritance.

## M8 — Ecosystem

- Package management.
- Editor setup.
- Documentation generation.
- Native C interoperability.
- Publishing.
- Performance and optimization.

You may adjust milestone boundaries when implementation dependencies require it, but preserve the overall architecture and goals.

# 15. Working Method

Before making changes:

1. Inspect the entire existing repository.
2. Identify existing projects, conventions, tests, and build tools.
3. Determine whether this is a new or existing implementation.
4. Write a concise architecture and implementation plan.
5. Identify risks and unresolved language rules.

Then implement.

Work in substantial, coherent batches. Avoid making dozens of tiny changes that never produce a usable result.

After each batch:

1. Build the solution.
2. Run relevant tests.
3. Fix regressions.
4. Add tests for new functionality.
5. Verify generated C# with the actual .NET compiler.
6. Verify end-to-end execution where applicable.
7. Update documentation.

Do not stop after writing a plan. Start implementing the first milestone.

If a design detail is ambiguous, make a conservative, documented decision that preserves future compatibility. Do not invent arbitrary semantics silently.

Do not ask for confirmation for every small implementation choice. Use engineering judgment and document significant decisions.

Do not claim completion based on code inspection alone. Run the actual build and tests.

# 16. Definition of Success

The initial implementation is successful when:

- The compiler builds successfully.
- The lexer and parser work independently.
- Veyra source produces valid C#.
- Roslyn/.NET successfully compiles the generated code.
- `veyra run` executes a real Veyra application.
- `veyra check` reports useful diagnostics.
- Automated tests cover the implemented language features.
- The architecture can accommodate additional syntax profiles without rewriting semantic analysis.
- The codebase is understandable and maintainable.

The long-term goal is a complete, extensible programming language and developer ecosystem.

**Build Veyra as a real programming language, not merely a transpiler prototype.**

Start by inspecting the workspace, then establish the architecture and implement M0 followed by the first working M1 vertical slice. Keep going through coherent milestones, reporting verified progress and any blockers honestly.
