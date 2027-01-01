# Migrating from Veyra 1.2.0 to 1.2.1

Veyra 1.2.1 is a backwards-compatible feature release. Existing 1.2.0 source code, manifests,
packages and publish targets continue to build without changes. (If you are upgrading from
1.1.0, see [MIGRATION_1.1_TO_1.2.md](MIGRATION_1.1_TO_1.2.md) first.)

## Upgrade steps

1. Download the 1.2.1 CLI archive for your platform from the GitHub Releases page (or the
   website Downloads page) and replace the previous CLI folder.
2. Install the updated VS Code extension:

   ```bash
   code --install-extension veyra-language-1.2.1.vsix
   ```

3. Verify versions:

   ```bash
   veyra --version        # veyra 1.2.1
   veyra lsp --version    # Veyra Language Server 1.2.1
   ```

4. Run `veyra restore` and `veyra build` to confirm existing projects still compile.
5. Rebuild any copy of the website so the Playground includes the interactive input bridge.

The Zed extension source metadata is updated to 1.2.1 in `editors/zed`; it is still installed
as a development extension and is not yet published in the Zed registry.

## What is new

- **`decimal`** backed by `System.Decimal`: literals such as `19.99` and `19.99m`, arithmetic
  (`+`, `-`, `*`, `/`, `%`), comparisons, equality, negative values, conversions, overloads
  and .NET interop. `System.Decimal` has finite precision (about 28-29 significant digits),
  not arbitrary precision.
- **`number`**: a real tagged representation (`VeyraNumber`) that accepts integers, unsigned
  integers, floats/doubles and decimals. It supports arithmetic, comparisons, variables,
  parameters, return values, collections and overloads. All numeric types convert implicitly
  to `number`; `number` with a float/double produces `double`, while `number` with
  integers/decimals stays `number`. `number` widens implicitly to `double`.
- **Native ranged `for` loops**: exclusive `0..10`, `0...10`, `0 until 10`, inclusive
  `0..=10`, and `range(stop)`, `range(start, end)`, `range(start, end, step)`. Ends are
  exclusive unless `..=` is used. Empty, negative-step and descending ranges work; a zero
  step is a compile-time diagnostic for constants and a runtime error for variables; integer
  limits are handled without overflow. Iteration allocates no collection.
- **Exponentiation `**`**: right-associative (`2 ** 3 ** 2 == 512`), binds tighter than `*`
  and `/`, and unary minus binds lower (`-2 ** 2 == -4`, `(-2) ** 2 == 4`). Integral,
  decimal, `number` and floating-point semantics are preserved where possible; `**=` is also
  supported.
- **Variadic functions and methods**: canonical `...values: T` plus C#-style
  `params values: T[]`. Variadics must be the last parameter and only one is allowed. Calls
  accept zero or more arguments, or pass an existing compatible list directly. Fixed
  overloads win ties; ambiguous variadic overloads report `VEY3119`.
- **`std.io.input()`**: `using std.io` provides `input(message) -> string`,
  `input<T>(message) -> T`, `input(message, T) -> T` and reliable contextual inference such
  as `age: uint = input("Age: ")`. Supported targets include `int`, `uint`, `float`,
  `double`, `decimal`, `number`, `bool`, `string`, `char` and other built-in numeric
  primitives. Both typed forms share one parser and validator. The same source runs on the
  desktop and in the browser Playground.

## Behavior changes to know

- Mixing `decimal` with `double`/`float` requires an explicit conversion (compiler diagnostic
  otherwise). `decimal` with integral values or decimals stays `decimal`.
- `input("...")` returns `string` unless the assignment, return, or call target reliably
  determines a supported input primitive type. Use `input<T>` or `input(msg, T)` when there
  is no reliable target.
- Input errors are not silently replaced with defaults. Invalid conversions and EOF produce
  errors; in desktop applications an uncaught error exits non-zero.
- Playground input is implemented by deterministic replay: each submitted line re-runs the
  program from the beginning with the collected values. This is intended for console-only
  Playground programs; external side effects before an `input()` call would repeat. Desktop
  builds read stdin directly without replay.
- `std.io` filesystem and stream functions remain desktop-only. Only `input()` is added to
  the browser Playground.
- Existing identifier names remain valid in normal expression/variable positions, but new
  language names (`decimal`, `number`, `range`, `until`, `params`) should not be used as
  user type names. No existing 1.2.0 program source changes are required.

## Rollback

Keep the 1.2.0 CLI archive until you have verified your projects. To roll back, restore the
1.2.0 folder on `PATH` and the previous VSIX; manifest and source files need no downgrade
edits. Browser-published output metadata uses `Veyra.Runtime/1.2.1`; republish with the
restored 1.2.0 CLI if you need old browser metadata.
