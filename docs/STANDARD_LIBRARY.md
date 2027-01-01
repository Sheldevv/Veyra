# Veyra Standard Library (1.2.1)

Veyra 1.1 adds semantic standard-library modules. Each module is an ordinary .NET metadata
class in `Veyra.Std` (`Veyra.Runtime.dll`), resolved through the same .NET metadata resolver as
package APIs, so generated programs call real C# methods and keep full type checking.

All modules are opt-in:

```veyra
import std.io
import std.text
import std.collections
import std.math
import std.time
import std.json
import std.env

using std.math          // clamp(...), sqrt(...), pi
using std.text as text  // alias-only: text.trim(...)
```

Access forms:

- Qualified: `std.math.clamp(10, 0, 5)` or `math.clamp(10, 0, 5)` after `import std.math`.
- Unqualified: `clamp(10, 0, 5)` and `pi` after `using std.math`.
- Aliased: `using std.math as m` then `m.clamp(...)`.
- Existing `import std` still provides Veyra 1.0 standard functions (`sqrt`, `parseInt`,
  `readFile`, `print`-adjacent assertions, etc.). No existing import was removed.

Error handling is consistent: operations that can fail throw a catchable Veyra `Error`
(`VeyraError`) with a clear message. IO, type, parse, range and serialization failures are
wrapped rather than leaking raw host exceptions. Use `try { ... } catch (Error err) { ... }`.

## Language support used with the library (1.2.1)

- `decimal` is backed by `System.Decimal` (finite precision, about 28-29 significant
  digits; not arbitrary precision). Literals include `19.99` and `19.99m`; `+`, `-`, `*`,
  `/`, `%`, comparisons, equality, negative values and conversions are supported.
- `number` is the tagged `VeyraNumber` type accepting integers, unsigned values, floats,
  doubles and decimals. Any numeric type converts implicitly to `number`; `number` with
  integers/decimals stays `number`; `number` with floats/doubles is `double`; `number`
  widens to `double`.
- `**` is right-associative exponentiation, tighter than `*` and `/`; unary minus binds
  lower (`-2 ** 2 == -4`).
- Ranges iterate directly in `for`: `0..10`, `0...10`, `0..=10`, `0 until 10` and
  `range(start, end[, step])`. Ends are exclusive unless `..=` is used; zero step is
  rejected; descending/empty ranges work; iteration is allocation-free.
- Variadic functions use `...values: T` (canonical) or `params values: T[]`; they must be
  the last parameter, may be empty, accept an existing compatible list directly, and
  report ambiguous variadic overloads with `VEY3119`.

## `std.io`

Typed console input plus text, bytes, directories, paths and text streams.

| Veyra function | Behavior |
| --- | --- |
| `input(message)` | Print `message`, read one complete line from stdin and return `string` (default type). |
| `input<T>(message)` | Print `message`, read one line and parse/return `T`. |
| `input(message, T)` | Type-token form; identical parsing and validation to `input<T>(message)`. |
| `readText(path)` / `writeText(path, contents)` / `appendText(path, contents)` | UTF-8 text file helpers. |
| `readLines(path)` / `writeLines(path, lines)` / `appendLines(path, lines)` | Line-oriented `string[]` helpers. |
| `readBytes(path)` / `writeBytes(path, bytes)` / `appendBytes(path, bytes)` | `byte[]` helpers. |
| `exists(path)` / `isFile(path)` / `isDirectory(path)` | Existence checks. |
| `createDirectory(path)` / `deleteFile(path)` / `deleteDirectory(path[, recursive])` | Directory and file management. |
| `listDirectory(path)` / `listFiles(path)` | Sorted absolute paths as `string[]`. |
| `copyFile(source, target[, overwrite])` / `moveFile(source, target[, overwrite])` | File copy/move. |
| `copyDirectory(source, target)` / `moveDirectory(source, target)` | Directory copy/move. |
| `combine(a, b[, c])` / `getFileName(path)` / `getFileNameWithoutExtension(path)` / `getDirectoryName(path)` / `getExtension(path)` / `getFullPath(path)` | Cross-platform path helpers. |
| `openRead(path)` / `openWrite(path)` / `openAppend(path)` | Return a `StreamHandle` (`readLine()`, `readToEnd()`, `write(text)`, `writeLine(text)`, `flush()`, `close()`, `atEnd`). |
| `copyStream(source, target)` | Copies text between two `StreamHandle` values and returns the character count. |

### Input details

Supported types are `int`, `uint`, `byte`, `sbyte`, `short`, `ushort`, `long`, `ulong`,
`float`, `double`, `decimal`, `number`, `bool`, `string`, `char`. Contextual inference is
used only when the assignment, return or call target reliably names a supported input
primitive (`age: uint = input("Age: ")`); otherwise `input(message)` returns `string`.
Explicit generic/type-token forms are validated at compile time. Empty lines are invalid
for numeric/boolean targets, invalid conversions and EOF report useful errors, and desktop
programs never silently return defaults. Desktop `std.io.input()` works in `veyra run` and
browser Playground uses the same source with an in-page input field.

Filesystem functions require a desktop runtime. In browser-wasm and the Playground only
`std.io.input()` is available; filesystem APIs are unavailable there.

## `std.text`

String manipulation and parsing. Indices and comparisons follow ordinal semantics where
relevant.

| Group | Functions |
| --- | --- |
| Case and trimming | `toUpper`, `toLower`, `capitalize`, `trim`, `trimStart`, `trimEnd` |
| Search and test | `startsWith`, `endsWith`, `contains`, `indexOf`, `lastIndexOf`, `isDigit(char)`, `isLetter(char)`, `isWhitespace(char)` |
| Transform | `replace`, `repeat`, `reverse`, `substring(value, start[, length])`, `padLeft(value, width[, padding])`, `padRight(value, width[, padding])` |
| Split and join | `split(value, separator)`, `splitWhitespace(value)`, `join(parts, separator)` |
| Formatting | `format(template, value)` — replaces `{}` with the formatted value. |
| Parsing | `parseInt(string)`, `parseLong(string)`, `parseFloat(string)` (throw `Error` on invalid input), `tryParseInt(string)`, `tryParseFloat(string)` (return `null`/value as `dynamic`). |

## `std.collections`

Utilities for Veyra lists, sets, dictionaries, stacks and queues. Veyra collection types map
directly to `VeyraList<T>`, `VeyraSet<T>` and `VeyraDict<T>` from the runtime.

| Group | Functions |
| --- | --- |
| List helpers | `range(start, count)`, `sort(list)`, `reverse(list)`, `distinct(list)`, `concat(a, b)` — overloads for `int`, `double` and `string` lists where applicable. |
| Set operations | `union(a, b)`, `intersect(a, b)`, `except(a, b)` — `int` and `string` set overloads. |
| Dictionary helpers | `keys(dict)`, `values(dict)`, `hasKey(dict, key)`, `getOrDefault(dict, key, fallback)`. |
| General | `count(value)` for lists, sets, dictionaries, strings and dynamic values. |
| Stack | `stack()`, `stackPush(stack, value)`, `stackPop(stack)`, `stackPeek(stack)`, `stackCount(stack)`, `stackIsEmpty(stack)`. |
| Queue | `queue()`, `queueEnqueue(queue, value)`, `queueDequeue(queue)`, `queuePeek(queue)`, `queueCount(queue)`, `queueIsEmpty(queue)`. |

Stack/queue helpers operate on `dynamic` handles and throw `Error` for invalid handles or
empty operations.

## `std.math`

Wraps `System.Math` with consistent Veyra names and error checks.

- Constants: `pi`, `e`, `tau`, `infinity`, `nan`.
- Functions: `sqrt`, `pow`, `abs`, `floor`, `ceil`, `round` (optionally decimal digits),
  `trunc`, `sign`, `min`, `max`, `clamp`, `lerp`, `inverseLerp`, `mapRange`, `degrees`,
  `radians`, `sin`, `cos`, `tan`, `asin`, `acos`, `atan`, `atan2`, `log`, `log10`, `log2`,
  `exp`.
- Random utilities: `seed(seed)`, `random()`, `randomInt(minimumInclusive, maximumExclusive)`,
  `randomRange(minimum, maximum)`. Invalid bounds throw `Error`.

## `std.time`

| Function | Behavior |
| --- | --- |
| `nowMillis()` / `nowSeconds()` | UTC Unix timestamps. |
| `nowUtc()` / `nowLocal()` | ISO 8601 round-trip strings. |
| `formatMillis(milliseconds, format)` | Formats a Unix timestamp using a .NET format string. |
| `parseMillis(text[, format])` | Parses ISO 8601 or an explicit format to Unix milliseconds; throws `Error` on failure. |
| `ticks()` / `elapsedMillis(startTicks)` / `elapsedSeconds(startTicks)` | Stopwatch-based high-resolution timing. |
| `monotonicMillis()` | Monotonic milliseconds. |
| `sleep(milliseconds)` | Sleeps; negative durations throw `Error`. |

## `std.json`

JSON values convert to Veyra-friendly dynamic data structures:

- JSON objects become string-keyed `VeyraDict<object?>` values (index with `value["key"]` or
  use `std.json.get*` helpers).
- JSON arrays become dynamic lists (`VeyraDynamicList`), indexable and iterable.
- JSON strings, numbers, booleans and `null` become Veyra strings, `long`/`double`, `bool` and
  `null`.

| Function | Behavior |
| --- | --- |
| `parse(text)` | Parses JSON; invalid JSON throws `Error` with the parser message. |
| `stringify(value)` / `stringifyPretty(value)` | Serializes primitives, lists, sets, dictionaries and dynamic JSON values. Cyclic values and depth over 128 throw `Error`. |
| `get(value, key)` | Returns a dynamic object member; missing keys throw `Error`. |
| `getString`, `getInt`, `getLong`, `getDouble`, `getBool` | Typed accessors; missing or wrong-typed keys throw a descriptive `Error`. |
| `hasKey(value, key)` | Checks object membership; non-objects throw `Error`. |

## `std.env`

| Function | Behavior |
| --- | --- |
| `getVariable(name)` / `get(name)` | Environment value or `""` when unset. |
| `hasVariable(name)` / `has(name)` | Whether the variable is set. |
| `tryGetVariable(name)` / `tryGet(name)` | Value or `null`. |
| `setVariable(name, value)` / `set(name, value)`, `unsetVariable(name)` / `unset(name)` | Modify the process environment. |
| `currentDirectory()` / `setCurrentDirectory(path)` | Read/change the working directory; invalid directories throw `Error`. |
| `arguments()` | Command-line arguments (excluding the executable) as `string[]`. |
| `machineName()`, `userName()`, `osVersion()`, `platform()` | Environment information. `platform()` returns `"windows"`, `"macos"`, `"linux"` or `"unknown"`. |
| `newLine()`, `processorCount()`, `processId()` | Newline sequence and process facts. |

## `std.browser` (browser-wasm only)

`import std.browser` gives access to JavaScript interop in browser WebAssembly applications:
`call`, `callText`, `callBool`, `callNumber`, `callInt` and `callAsync`. The module compiles in
desktop projects, but calling its functions outside `browser-wasm` raises a catchable `Error`
with publish guidance. See [JAVASCRIPT_INTEROP.md](JAVASCRIPT_INTEROP.md) for signatures,
examples and limits. The Playground blocks `std.browser`.

## Compatibility

- Veyra 1.0 programs that use `import std` or only existing language features compile and run
  unchanged.
- New modules are additive and require an explicit `import std.<module>` or
  `using std.<module>`.
- New collection mappings allow .NET metadata methods returning `VeyraList<T>`,
  `VeyraSet<T>` or `VeyraDict<T>` to appear as Veyra `T[]`, `set[T]` and `dict[T]`.
