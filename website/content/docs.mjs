import { codeBlock, escapeHtml } from '../highlight.mjs';

const cb = (code, opts) => codeBlock(code, opts);

export const docCategories = ['Language', 'Toolchain', '.NET & targets', 'Guides'];

export const docs = [
  {
    slug: 'language',
    category: 'Language',
    title: 'Language syntax and semantics',
    summary: 'The Veyra grammar at a glance: files, declarations, statements, expressions, comments and formatting conventions.',
    html: `
<p>Veyra source files use the <code>.vey</code> extension and UTF-8 text. The default language profile uses brace-delimited blocks; indentation-sensitive syntax is available through profiles. Line breaks terminate statements unless the expression clearly continues (open parentheses, brackets, braces, or a trailing operator). Semicolons are optional.</p>
<h2>Program structure</h2>
<p>A file can contain <code>import</code> directives, <code>using</code> directives, top-level statements, and top-level declarations (functions, classes, structs, enums, namespaces). When an executable program has a <code>main</code> function, it is the entry point. Programs can also run top-level statements directly.</p>
${cb(`import std
import System

using System

class Counter(start: int) {
    value = start
    fn increment() {
        self.value += 1
    }
}

fn main() {
    counter = Counter(10)
    counter.increment()
    print("value=" + toString(counter.value))
}`)}
<h2>Comments</h2>
<p>Line comments start with <code>//</code> (and <code>#</code> is accepted as a line comment). Block comments use <code>/* ... */</code>.</p>
<h2>Statements</h2>
<ul>
  <li>Variable declarations and assignments, including compound assignments <code>+=</code>, <code>-=</code>, <code>*=</code>, <code>/=</code>, <code>%=</code>, and <code>++</code>/<code>--</code>.</li>
  <li><code>if</code>, <code>else if</code>, <code>else</code>; <code>while</code>; <code>loop</code>; C-style <code>for (init; condition; step)</code>; <code>for (name in iterable)</code> (including native ranges); <code>switch</code>; <code>match</code>.</li>
  <li><code>break</code>, <code>continue</code>, <code>return</code>, <code>throw</code>, <code>try</code>/<code>catch</code>/<code>finally</code>.</li>
  <li>Expression statements such as function and method calls.</li>
</ul>
<h2>Expressions</h2>
<p>Supported operators include arithmetic, comparison, logical <code>&amp;&amp;</code>, <code>||</code>, <code>!</code>, bitwise operators, null coalescing, ternary <code>condition ? a : b</code> and exponentiation <code>**</code>. Exponentiation binds more tightly than <code>*</code> and <code>/</code>, is right-associative (<code>2 ** 3 ** 2</code> is <code>512</code>), and unary minus binds lower than <code>**</code> (<code>-2 ** 2</code> is <code>-4</code>; use <code>(-2) ** 2</code> for <code>4</code>). String templates use backticks with <code>\${expression}</code> interpolation. Lambdas use <code>(x) =&gt; expression</code> or <code>(a, b) =&gt; { ... }</code>.</p>
${cb(`import std

fn main() {
    name = "Veyra"
    print(\`Hello, \${name}! 2 + 2 = \${2 + 2}\`)
    doubled = [1, 2, 3].map((n) => n * 2)
    print(toString(doubled))
    label = 5 > 3 ? "bigger" : "smaller"
    print(label)
}`)}
<h2>Ranged for loops</h2>
<p>Ranges work directly in <code>for (name in ...)</code>: <code>0..10</code> and <code>0...10</code> are exclusive (0 through 9), <code>0..=10</code> is inclusive (0 through 10), and <code>0 until 10</code> is exclusive. <code>range(stop)</code> iterates <code>0..stop</code>, <code>range(start, end)</code> uses step 1, and <code>range(start, end, step)</code> accepts negative or positive steps. The end is always exclusive by default. A zero step is rejected, descending and empty ranges work naturally, and iteration is allocation-free. The loop variable is a 64-bit signed integer; ranges stop safely at integer limits instead of overflowing or looping forever.</p>
${cb(`using std

fn main() {
    for (i in 0..=3) { print(i) }
    for (i in range(10, 0, -2)) { print(i) }
}`)}
<h2>Formatting</h2>
<p><code>veyra format</code> reformats files with the active profile. <code>veyra format --check</code> fails with <code>VEY5132</code> if any file would change, which makes it suitable for CI.</p>`,
  },
  {
    slug: 'types',
    category: 'Language',
    title: 'Type system',
    summary: 'Primitive types, lists, arrays, sets, dictionaries, nullable and dynamic values, inference and conversions.',
    html: `
<p>Veyra is statically typed with inference for local variables. Function parameters, return types and class fields can be annotated; the semantic analyzer checks calls, assignments, member access and overloads before C# generation.</p>
<h2>Primitive types</h2>
<table class="doc-table"><thead><tr><th>Type</th><th>Description</th></tr></thead><tbody>
<tr><td><code>int</code></td><td>32-bit signed integer (C# <code>int</code>).</td></tr>
<tr><td><code>long</code></td><td>64-bit signed integer (C# <code>long</code>).</td></tr>
<tr><td><code>float</code>, <code>double</code></td><td>Floating-point numbers; <code>double</code> is the default for floating literals.</td></tr>
<tr><td><code>decimal</code></td><td>Backed by .NET <code>System.Decimal</code> (about 28-29 significant digits, finite precision). Literals include <code>19.99</code>, <code>19.99m</code> and negative values; arithmetic, comparisons and decimal/integral conversions preserve decimal scale.</td></tr>
<tr><td><code>number</code></td><td>Tagged general numeric value (integer, unsigned integer, double or decimal) from <code>Veyra.Runtime.VeyraNumber</code>. Accepts all supported numeric values and supports arithmetic, comparisons, parameters, returns, collections and overloads.</td></tr>
<tr><td><code>range</code></td><td>Native integer range value produced by range expressions and <code>range(...)</code>; iterated without allocating a collection.</td></tr>
<tr><td><code>bool</code></td><td><code>true</code> or <code>false</code>.</td></tr>
<tr><td><code>char</code></td><td>Single character in single quotes.</td></tr>
<tr><td><code>string</code></td><td>Immutable UTF-16 text in double or single quotes, or a backtick template string.</td></tr>
<tr><td><code>void</code></td><td>No return value, used on functions and .NET methods.</td></tr>
<tr><td><code>dynamic</code></td><td>Resolved at runtime; useful for JSON and loosely typed interop.</td></tr>
<tr><td><code>object</code></td><td>Any .NET value.</td></tr>
</tbody></table>
<h2>Decimal and number promotion</h2>
<ul>
  <li><code>decimal</code> with integers or decimals stays <code>decimal</code>. Mixing <code>decimal</code> with <code>double</code>/<code>float</code> requires an explicit conversion and reports a diagnostic otherwise.</li>
  <li><code>number</code> with integers, unsigned values or decimals stays <code>number</code> (the runtime tagged value keeps the operand kinds). <code>number</code> with <code>float</code>/<code>double</code> produces <code>double</code>. All numeric types convert implicitly to <code>number</code>; <code>number</code> widens implicitly to <code>double</code>.</li>
  <li>Use <code>decimal(x)</code>, <code>number(x)</code>, <code>double(x)</code>, <code>int(x)</code> and similar explicit conversions when narrowing or changing representation. .NET Decimal is a finite-precision type, not arbitrary precision.</li>
  <li><code>**</code> preserves the operand family: integral powers compute exactly in <code>number</code> where possible, decimal powers stay <code>decimal</code>, and floating-point powers use <code>double</code>.</li>
</ul>
<h2>Collection types</h2>
<ul>
  <li><code>T[]</code> is a growable list (<code>VeyraList&lt;T&gt;</code>) with methods such as <code>add</code>, <code>map</code>, <code>filter</code> and <code>reduce</code>.</li>
  <li><code>T[n]</code> is a fixed-size array.</li>
  <li><code>set[T]</code> is a set of unique values; a brace literal with comma-separated values and no colons (such as <code>{"a", "b"}</code>) creates a set.</li>
  <li><code>dict[T]</code> is an insertion-ordered string-keyed dictionary; <code>{"key": value}</code> literals create dictionaries.</li>
</ul>
<h2>Inference and conversions</h2>
<p><code>x = 10</code> infers <code>int</code>. Explicit annotations (<code>x: double = 10</code>) and typed function signatures guide overload resolution. Numeric conversions follow C# semantics when the compiler emits code; use explicit conversions for narrowing. <code>toString(value)</code> from <code>import std</code> formats any value for output.</p>
${cb(`import std

fn main() {
    count: int = 7
    ratio: double = count / 2.0
    items: string[] = ["a", "b"]
    lookup: dict[int] = {"a": 1}
    print(toString(ratio) + " " + toString(items.length) + " " + toString(lookup["a"]))
}`)}
<h2>Nullability</h2>
<p>Reference values can be null where the underlying .NET type allows it. Dictionary lookups for a missing key throw a catchable Veyra error. .NET nullable annotations are respected by metadata lookup where available.</p>`,
  },
  {
    slug: 'variables',
    category: 'Language',
    title: 'Variables and constants',
    summary: 'Declaring locals, constants, scoping rules, assignment, definite assignment and compound operators.',
    html: `
<p>Declare a local with <code>name = expression</code> (inferred) or <code>name: Type = expression</code> (explicit). A declaration without an initializer requires a type and must be assigned before it is read; reading an unassigned variable is a semantic error.</p>
${cb(`import std

fn main() {
    total = 0
    total += 5
    total++
    message: string = "total=" + toString(total)
    print(message)

    const limit = 3
    for (i in [0, 1, 2]) {
        if i < limit { print("i=" + toString(i)) }
    }
}`)}
<h2>Constants</h2>
<p><code>const name = value</code> creates an immutable binding. Assigning to a constant reports <code>VEY3005</code>. Constants are available anywhere in the scope where they are declared.</p>
<h2>Scope</h2>
<p>Bindings are block-scoped. A variable declared inside an <code>if</code>, loop, function, <code>try</code> or <code>catch</code> block is not visible outside it. Inner declarations can shadow outer names; the compiler warns or reports conflicts where the language rules require it. Class fields declared as <code>name = value</code> in a class body are accessed through <code>self.name</code> inside methods (or directly when unambiguous).</p>
<h2>Destructuring and multiple values</h2>
<p>Use assignment for one value at a time. Struct and class construction uses positional or named construction at declaration: <code>Point(1, 2)</code>. There is no tuple type; return a class or struct when several values are needed.</p>`,
  },
  {
    slug: 'functions',
    category: 'Language',
    title: 'Functions',
    summary: 'Function declarations, parameters, return types, expression bodies, lambdas, recursion and visibility.',
    html: `
<p>Functions are declared with <code>fn</code>. Parameters may be typed; return types follow <code>-&gt;</code>. A function without a return type is <code>void</code> and may use a bare <code>return</code> to exit early.</p>
${cb(`import std

fn add(a: int, b: int) -> int {
    return a + b
}

fn max3(a: int, b: int, c: int) -> int {
    if a >= b && a >= c { return a }
    if b >= a && b >= c { return b }
    return c
}

fn main() {
    print(toString(add(2, 3)))
    print(toString(max3(4, 9, 7)))
}`)}
<h2>Variadic parameters</h2>
<p>A function or method can accept zero or more typed trailing arguments. The canonical syntax is <code>...values: T</code>; the C#-inspired <code>params values: T[]</code> form behaves the same. Variadic parameters must be last and only one is allowed. Ordinary parameters come first, and calls may pass zero arguments, individual values, or an existing compatible <code>T[]</code> list directly. A fixed overload is preferred when its signature matches; ambiguous variadic overloads report <code>VEY3119</code>.</p>
${cb(`using std

fn Sum(...values: decimal) -> decimal {
    result: decimal = 0
    for (value in values) { result += value }
    return result
}

fn main() {
    print(Sum())
    print(Sum(1.5, 2.5, 3))
}`)}
<h2>Visibility and static functions</h2>
<p>Declarations can be marked <code>public</code> or <code>private</code> (file-local default is private to the assembly). Modifiers are parsed at the top level and inside classes. <code>static</code> is allowed on class members and does not require <code>self</code>.</p>
<h2>Lambdas</h2>
<p>Lambdas capture variables from the enclosing scope and can be passed to functions or stored in variables where a function type is expected:</p>
${cb(`import std

fn apply(value: int, transform: dynamic) -> int {
    return transform(value)
}

fn main() {
    factor = 10
    scale = (n) => n * factor
    print(toString(apply(4, scale)))
    print(toString([1, 2, 3].map((n) => n + 1)))
}`)}
<h2>Recursion</h2>
<p>Functions can call themselves and each other. Deep recursion is limited by the available stack; the Playground additionally caps call depth at 400 for safety.</p>
<h2>Return values</h2>
<p>A non-void function must return a value on all reachable paths. Returning a value from a void function or omitting a required return is reported by semantic analysis before C# generation.</p>`,
  },
  {
    slug: 'classes',
    category: 'Language',
    title: 'Classes, structs and enums',
    summary: 'Primary constructors, fields, methods, inheritance, overriding, self, super, structs, enums, match and switch.',
    html: `
<p>Classes combine fields and methods. Primary constructor parameters in parentheses become fields of the same name, so <code>self.name</code> reads the constructor argument. Additional fields use <code>name = value</code> or <code>name: Type = value</code> in the class body.</p>
${cb(`import std

class Animal(name: string) {
    health = 100
    fn speak() -> string {
        return self.name + " makes a sound"
    }
    fn heal(amount: int) {
        self.health += amount
    }
}

class Dog(name: string, breed: string) extends Animal(name) {
    override fn speak() -> string {
        return self.name + " (" + self.breed + ") says woof"
    }
}

fn main() {
    dog = Dog("Rex", "corgi")
    dog.heal(15)
    print(dog.speak())
    print("health=" + toString(dog.health))
}`)}
<h2>Inheritance</h2>
<p>Use <code>extends Base(args)</code> to inherit. Methods that replace a base method require <code>override</code>. Inside an override, <code>super.method(args)</code> calls the base implementation. Overriding a method that does not exist or forgetting <code>override</code> is a semantic error.</p>
<h2>Structs</h2>
<p>Structs define named fields and are constructed positionally. They are value types in generated C#.</p>
${cb(`import std

struct Point {
    x: int
    y: int
}

fn main() {
    p = Point(3, 4)
    print(toString(p.x * p.x + p.y * p.y))
}`)}
<h2>Enums</h2>
<p>Enums declare named integer constants that match .NET enum metadata:</p>
${cb(`import std

enum Color {
    Red,
    Green,
    Blue
}

fn main() {
    c = Color.Green
    print(match c {
        Color.Red => "red",
        Color.Green => "green",
        _ => "other"
    })
}`)}
<h2>Match and switch</h2>
<p><code>match</code> is an expression: arms use <code>pattern =&gt; result</code> (or block if statements are needed), separated by commas or newlines, with <code>_</code> as the wildcard. Patterns can be literals, enum members, and simple comparisons. <code>switch</code> is the statement form with <code>case</code> and <code>default</code>. Duplicate <code>default</code> is <code>VEY2112</code>.</p>
<h2>toString formatting</h2>
<p>Formatting a class instance uses its generated C# type; provide a method such as <code>describe()</code> or override <code>ToString</code> through .NET interop when you need custom text.</p>`,
  },
  {
    slug: 'collections',
    category: 'Language',
    title: 'Collections',
    summary: 'Lists, arrays, sets, dictionaries and their methods, plus higher-order operations and iterating with for-in.',
    html: `
<p>Collections are the most-used part of Veyra programs. Collection literals infer their element types and compile to Veyra runtime collection types.</p>
<h2>Lists</h2>
<p><code>[1, 2, 3]</code> creates a list. Lists are growable and preserve insertion order.</p>
<table class="doc-table"><thead><tr><th>Method</th><th>Behavior</th></tr></thead><tbody>
<tr><td><code>add(value)</code></td><td>Appends a value.</td></tr>
<tr><td><code>insert(index, value)</code></td><td>Inserts at an index; out-of-range is an error.</td></tr>
<tr><td><code>remove(value)</code></td><td>Removes the first matching value; returns a bool.</td></tr>
<tr><td><code>removeAt(index)</code></td><td>Removes the item at an index.</td></tr>
<tr><td><code>contains(value)</code>, <code>indexOf(value)</code></td><td>Membership and position lookup.</td></tr>
<tr><td><code>clear()</code>, <code>length</code></td><td>Reset and size.</td></tr>
<tr><td><code>map(fn)</code>, <code>filter(fn)</code>, <code>forEach(fn)</code></td><td>Transform, filter and visit elements.</td></tr>
<tr><td><code>any(fn)</code>, <code>all(fn)</code>, <code>reduce(seed, fn)</code></td><td>Predicates and accumulation.</td></tr>
</tbody></table>
${cb(`import std

fn main() {
    values = [3, 1, 4, 1, 5]
    values.add(9)
    values.insert(0, 0)
    print(toString(values))
    print(toString(values.filter((n) => n > 2)))
    print(toString(values.map((n) => n * 2)))
    print(toString(values.reduce(0, (a, b) => a + b)))
}`)}
<h2>Fixed arrays</h2>
<p>Fixed arrays use the type <code>T[n]</code> and are initialized with <code>[value, ...]</code> where the length matches. Indexing is zero-based; invalid indexes raise a catchable runtime error.</p>
<h2>Dictionaries</h2>
<p><code>{"Ada": 98, "Linus": 91}</code> creates a dictionary with string keys. Read and write with <code>dict["key"] = value</code>. Methods include <code>keys()</code>, <code>values()</code>, <code>contains(key)</code>, <code>remove(key)</code>, <code>clear()</code>, <code>get(key)</code>, <code>set(key, value)</code> and <code>length</code>. Reading a missing key throws a catchable runtime error.</p>
${cb(`import std

fn main() {
    scores = {"Ada": 98, "Linus": 91}
    scores["Grace"] = 100
    for name in scores.keys() {
        print(name + " -> " + toString(scores[name]))
    }
    print("count=" + toString(scores.length))
}`)}
<h2>Sets</h2>
<p>Sets store unique values in insertion order. A brace literal without colons is a set literal, and an expected <code>set[T]</code> type also gives the literal that type. Combine sets with <code>std.collections.union</code>/<code>intersect</code>/<code>except</code>. Methods include <code>add</code>, <code>remove</code>, <code>contains</code>, <code>length</code> and <code>clear</code>.</p>
${cb(`import std

fn main() {
    unique = {"veyra", "dotnet", "veyra"}
    unique.add("wasm")
    print(toString(unique.contains("wasm")))
    print(toString(unique.length))
}`)}
<h2>Iteration</h2>
<p><code>for (value in list)</code> visits each element. For dictionaries, iterate <code>dict.keys()</code> (or <code>dict.values()</code>) and look up values. To loop over a numeric sequence, iterate a list or use <code>std.collections.range(start, count)</code>, which returns a list of integers.</p>`,
  },
  {
    slug: 'namespaces',
    category: 'Language',
    title: 'Namespaces, imports and using',
    summary: 'How Veyra resolves local files, standard modules, user namespaces and .NET namespaces with import, using and aliases.',
    html: `
<p>Veyra has one import mechanism for several kinds of namespaces:</p>
<ul>
  <li><code>import std</code> brings in the legacy global standard functions: <code>print</code>, <code>readLine</code>, <code>toString</code>, <code>parseInt</code>, <code>parseFloat</code>, <code>panic</code>, <code>assert</code>, math helpers, file helpers and <code>sleep</code>.</li>
  <li><code>import std.math</code> (or another module) imports a standard module. Access members as <code>math.sqrt(2.0)</code>, or add <code>using std.math</code> to call <code>sqrt(2.0)</code> directly.</li>
  <li><code>import System</code> imports a .NET namespace. Access types as <code>System.Console</code> or add <code>using System</code> to write <code>Console</code>.</li>
  <li><code>import "utils.vey"</code> imports a local Veyra source file relative to the importing file.</li>
  <li><code>import MyNamespace</code> imports declarations from a <code>namespace MyNamespace { ... }</code> block.</li>
</ul>
${cb(`import std
import std.text
import System
using System
using std.text

namespace Geometry {
    public fn area(width: int, height: int) -> int {
        return width * height
    }
}

fn main() {
    print(trim("  spaced  "))
    print(toString(std.text.toUpper("veyra")))
    Console.WriteLine("area=" + toString(Geometry.area(3, 4)))
}`)}
<h2>Aliases</h2>
<p><code>import Namespace as Alias</code> lets you refer to members through a shorter name when two namespaces contain conflicting names. <code>using Namespace as Alias</code> is not needed; prefer <code>import ... as</code> with qualified access.</p>
<h2>Name resolution order</h2>
<p>Unqualified names resolve in this order: local variables and parameters, members of the enclosing type via <code>self</code>, names brought in by <code>using</code>, declarations in the current namespace/file, then imported namespaces. If two <code>using</code> directives bring the same simple name into scope, the reference is reported as ambiguous; qualify it or use an alias.</p>
<h2>Standard module list</h2>
<p>The recognized standard modules are <code>std.io</code>, <code>std.text</code>, <code>std.collections</code>, <code>std.math</code>, <code>std.time</code>, <code>std.json</code>, <code>std.env</code> and <code>std.browser</code>. See <a href="/docs/standard-library.html">Standard library</a>.</p>`,
  },
  {
    slug: 'standard-library',
    category: 'Language',
    title: 'Standard library',
    summary: 'Reference for import std functions and the std.io, std.text, std.collections, std.math, std.time, std.json, std.env and std.browser modules.',
    html: `
<p>Standard library modules map to runtime classes in <code>Veyra.Std</code>. They are available in desktop builds; browser-wasm supports the managed modules and adds <code>std.browser</code>, while filesystem modules are desktop-only. The Playground supports a safe subset.</p>
<h2>import std</h2>
<table class="doc-table"><thead><tr><th>Function</th><th>Purpose</th></tr></thead><tbody>
<tr><td><code>print(value, ...)</code></td><td>Format values with spaces and write a line to stdout.</td></tr>
<tr><td><code>readLine()</code></td><td>Read one line from stdin.</td></tr>
<tr><td><code>toString(value)</code></td><td>Format any value as text.</td></tr>
<tr><td><code>parseInt(text)</code>, <code>parseFloat(text)</code></td><td>Parse numbers using invariant culture; throws on invalid input.</td></tr>
<tr><td><code>panic(message)</code>, <code>assert(condition[, message])</code></td><td>Throw a catchable <code>VeyraError</code>.</td></tr>
<tr><td><code>sqrt</code>, <code>pow</code>, <code>abs</code>, <code>floor</code>, <code>ceil</code>, <code>round</code>, <code>min</code>, <code>max</code>, <code>random</code></td><td>Numeric helpers (prefer <code>std.math</code> for new code).</td></tr>
<tr><td><code>readFile</code>, <code>writeFile</code>, <code>appendFile</code>, <code>fileExists</code>, <code>directoryExists</code>, <code>deleteFile</code></td><td>Filesystem helpers (desktop only).</td></tr>
<tr><td><code>now()</code>, <code>sleep(ms)</code>, <code>exit(code)</code></td><td>Time and process helpers.</td></tr>
</tbody></table>
<h2>std.text</h2>
<p>String helpers: <code>toUpper</code>, <code>toLower</code>, <code>trim</code>, <code>trimStart</code>, <code>trimEnd</code>, <code>startsWith</code>, <code>endsWith</code>, <code>contains</code>, <code>indexOf</code>, <code>lastIndexOf</code>, <code>replace</code>, <code>repeat</code>, <code>reverse</code>, <code>substring</code>, <code>split</code>, <code>splitWhitespace</code>, <code>join</code>, <code>capitalize</code>, <code>padLeft</code>, <code>padRight</code>, <code>isDigit</code>, <code>isLetter</code>, <code>isWhitespace</code>, <code>format(template, value)</code>, <code>parseInt</code>, <code>parseLong</code>, <code>parseFloat</code>, <code>tryParseInt</code>, <code>tryParseFloat</code>.</p>
${cb(`import std
import std.text

fn main() {
    print(text.format("Hello, {}! Score: {1}", ["Veyra", 100]))
    print(text.join(text.split("a,b,c", ","), " | "))
}`)}
<h2>std.math</h2>
<p>Constants <code>pi</code>, <code>e</code>, <code>tau</code>, <code>infinity</code>, <code>NaN</code>; functions <code>sqrt</code>, <code>pow</code>, <code>abs</code>, <code>floor</code>, <code>ceil</code>, <code>round</code>, <code>trunc</code>, <code>sign</code>, <code>min</code>, <code>max</code>, <code>clamp</code>, <code>lerp</code>, <code>inverseLerp</code>, <code>mapRange</code>, <code>degrees</code>, <code>radians</code>, trigonometry (<code>sin</code>, <code>cos</code>, <code>tan</code>, <code>asin</code>, <code>acos</code>, <code>atan</code>, <code>atan2</code>), logarithms (<code>log</code>, <code>log10</code>, <code>log2</code>), <code>exp</code>, and random helpers <code>random</code>, <code>randomInt</code>, <code>randomRange</code>, <code>seed</code>.</p>
<h2>std.collections</h2>
<p><code>range(start, count)</code>, <code>sort</code>, <code>reverse</code>, <code>distinct</code>, <code>concat</code>, <code>union</code>, <code>intersect</code>, <code>except</code>, <code>keys</code>, <code>values</code>, <code>hasKey</code>, <code>getOrDefault</code>, <code>count</code>, plus stack and queue helpers (<code>stack</code>, <code>stackPush</code>, <code>stackPop</code>, <code>stackPeek</code>, <code>stackCount</code>, <code>stackIsEmpty</code>; <code>queue</code>, <code>queueEnqueue</code>, <code>queueDequeue</code>, <code>queuePeek</code>, <code>queueCount</code>, <code>queueIsEmpty</code>).</p>
<h2>std.io</h2>
<p><code>using std.io</code> provides typed console input plus file and directory operations. <code>input(message)</code> reads a full line and returns <code>string</code>. <code>input&lt;T&gt;(message)</code> and <code>input(message, T)</code> are equivalent typed forms sharing one parser and validator; supported targets are <code>int</code>, <code>uint</code>, <code>byte</code>, <code>sbyte</code>, <code>short</code>, <code>ushort</code>, <code>long</code>, <code>ulong</code>, <code>float</code>, <code>double</code>, <code>decimal</code>, <code>number</code>, <code>bool</code>, <code>string</code> and <code>char</code>. Unsupported type tokens are rejected at compile time.</p>
${cb(`using std
using std.io

fn main() {
    name = input("Name: ")
    age = input<uint>("Age: ")
    price = input("Price: ", decimal)
    enabled: bool = input("Enabled? ")
    print(\`\${name}: \${age}, \${price}, \${enabled}\`)
}`)}
<p>Contextual inference applies only when the assignment, return or argument target is a supported input primitive: <code>age: uint = input("Age: ")</code> requests <code>uint</code>. Without a reliable target, <code>input("Name: ")</code> returns <code>string</code>; use a generic argument or type token otherwise. The prompt is printed before reading. Invalid conversions and EOF report clear errors instead of returning silent defaults. The same source works in desktop builds and the browser Playground; in the Playground, each request pauses execution and shows an input field in the page.</p>
<p>File and directory operations (desktop only, since the browser has no filesystem):</p> <code>readText</code>, <code>writeText</code>, <code>appendText</code>, <code>readLines</code>, <code>writeLines</code>, <code>appendLines</code>, <code>readBytes</code>, <code>writeBytes</code>, <code>appendBytes</code>, <code>exists</code>, <code>isFile</code>, <code>isDirectory</code>, <code>createDirectory</code>, <code>deleteFile</code>, <code>deleteDirectory</code>, <code>listDirectory</code>, <code>listFiles</code>, <code>copyFile</code>, <code>moveFile</code>, <code>copyDirectory</code>, <code>moveDirectory</code>, path helpers (<code>getFileName</code>, <code>getDirectoryName</code>, <code>getExtension</code>, <code>getFileNameWithoutExtension</code>, <code>getFullPath</code>, <code>combine</code>) and streams (<code>openRead</code>, <code>openWrite</code>, <code>openAppend</code>, <code>copyStream</code>).</p>
<div class="callout warn"><strong>Filesystem functions are desktop only.</strong> <code>std.io.input()</code> works on desktop and in the browser Playground. Other <code>std.io</code> file/directory functions need a real filesystem and are unavailable in browser-wasm and the Playground.</div>
<h2>Ranges and exponentiation</h2>
<p>Ranges are language expressions, not collections: <code>0..10</code>, <code>0...10</code>, <code>0..=10</code>, <code>0 until 10</code> and <code>range(start, end[, step])</code> all iterate integers efficiently in <code>for</code>. Exclusive ends are the default; use <code>..=</code> for an inclusive upper bound. Steps may be negative, empty ranges produce no iterations, and a zero step is a compile-time or runtime error. <code>**</code> is right-associative exponentiation that preserves integer, decimal and double semantics where possible. See <a href="/docs/language.html">Language syntax</a> for examples.</p>
<h2>std.time</h2>
<p><code>nowMillis</code>, <code>nowSeconds</code>, <code>nowUtc</code>, <code>nowLocal</code>, <code>formatMillis</code>, <code>parseMillis</code>, <code>sleep</code>, <code>ticks</code>, <code>elapsedMillis</code>, <code>elapsedSeconds</code>, <code>monotonicMillis</code>.</p>
<h2>std.json</h2>
<p><code>parse(text)</code>, <code>stringify(value)</code>, <code>stringifyPretty(value)</code>, <code>get</code>, <code>getString</code>, <code>getInt</code>, <code>getLong</code>, <code>getDouble</code>, <code>getBool</code>, <code>hasKey</code>. JSON objects become Veyra dictionaries, arrays become lists, and numbers become integers or doubles. <code>std.json</code> is desktop-only in 1.2 and not available in the Playground.</p>
<h2>std.env</h2>
<p><code>get</code>, <code>getVariable</code>, <code>has</code>, <code>hasVariable</code>, <code>tryGet</code>, <code>tryGetVariable</code>, <code>set</code>, <code>setVariable</code>, <code>unset</code>, <code>unsetVariable</code>, <code>currentDirectory</code>, <code>setCurrentDirectory</code>, <code>arguments</code>, <code>machineName</code>, <code>userName</code>, <code>osVersion</code>, <code>newLine</code>, <code>processorCount</code>, <code>processId</code>, <code>platform</code>.</p>
<h2>std.browser</h2>
<p>JavaScript interop for <code>browser-wasm</code>: <code>call</code>, <code>callText</code>, <code>callBool</code>, <code>callNumber</code>, <code>callInt</code>, <code>callAsync</code>. See <a href="/docs/javascript-interop.html">JavaScript interop</a>.</p>
<h2>Assets</h2>
<p>The built-in <code>Assets</code> API reads files declared in <code>[assets]</code>: <code>Assets.exists(path)</code>, <code>Assets.readText(path)</code>, <code>Assets.readBytes(path)</code> and <code>Assets.load(path)</code>. Paths are relative to the configured asset root. <code>Assets.load</code> extracts a file to disk and is desktop-only; the read methods work in browser-wasm as well.</p>`,
  },
  {
    slug: 'attributes',
    category: 'Language',
    title: 'Attributes and supported features',
    summary: 'The @link imports attribute for native headers, supported language features, profiles and intentional limits of Veyra 1.2.',
    html: `
<h2>Import attributes</h2>
<p>Veyra supports one import attribute: <code>@link("library")</code> on a native C header import. It is used for native interop on desktop targets and links the generated C# project against the named native library.</p>
${cb(`import "native/demo.h" @link("demo")

fn main() {
    print("calls into the linked native library")
}`)}
<ul>
  <li>Only <code>@link</code> is recognized; another attribute reports <code>VEY2007</code>.</li>
  <li>The argument must be a string; a missing library name reports <code>VEY2008</code>.</li>
  <li><code>@link</code> on a local <code>.vey</code> import reports <code>VEY2006</code>.</li>
  <li>Native header imports are rejected for <code>browser-wasm</code> with <code>VEY5444</code>.</li>
</ul>
<p>There is no general-purpose attribute or reflection system in Veyra 1.2. Custom C# attributes cannot be applied to Veyra declarations.</p>
<h2>Supported language features</h2>
<ul>
  <li>Functions and recursion; typed parameters and returns; expression-bodied functions.</li>
  <li>Classes with primary constructors, fields, methods, inheritance, <code>override</code>, <code>super</code>, <code>self</code>, static and visibility modifiers.</li>
  <li>Structs and enums; <code>match</code> expressions and <code>switch</code> statements.</li>
  <li>Lists, arrays, sets, dictionaries and higher-order list methods.</li>
  <li>Lambdas with expression and block bodies.</li>
  <li>String interpolation with backtick templates.</li>
  <li><code>try</code>/<code>catch</code>/<code>finally</code> and <code>throw new Error(message)</code>.</li>
  <li><code>for-in</code>, C-style <code>for</code>, <code>while</code>, <code>loop</code> and <code>switch</code>.</li>
  <li>Namespaces, imports, <code>using</code>, aliases, local file imports and .NET namespace imports.</li>
  <li>Language profiles via <code>.langdef</code> for alternative block and variable syntax styles.</li>
  <li>Native C header imports with <code>@link</code> on desktop targets.</li>
</ul>
<h2>Not supported in 1.2</h2>
<ul>
  <li>Interfaces, generics on user types, extension methods, operator overloading and user-defined attributes.</li>
  <li>Async/await and threads in Veyra source. Browser async work uses <code>std.browser.callAsync</code> with a callback.</li>
  <li>Native package libraries in <code>browser-wasm</code>; see <a href="/docs/browser-wasm.html">Browser WebAssembly</a>.</li>
  <li>A first-party package registry or package publishing. Dependencies use NuGet.</li>
</ul>`,
  },
  {
    slug: 'manifests',
    category: 'Toolchain',
    title: 'Project manifests',
    summary: 'Every section of veyra.toml: project, language, build, dotnet, assets, dependencies, packages, publish and compiler settings.',
    html: `
<p><code>veyra.toml</code> marks the root of a Veyra project. <code>veyra new</code> writes a default manifest; <code>veyra init</code> adds one to an existing folder. Paths are relative to the manifest directory. Invalid TOML reports <code>VEY51xx</code> diagnostics with the offending line and column.</p>
<h2>Full example</h2>
${cb(`[project]
name = "MyApp"
version = "0.1.0"
entry = "src/main.vey"

[language]
profile = "Default"

[build]
target = "executable"
configuration = "Debug"
sources = ["src"]

[dotnet]
target_framework = "net10.0"

[dependencies]
"Raylib-cs" = "8.1.0"

[packages]
sources = { nuget = "https://api.nuget.org/v3/index.json" }

[assets]
directories = ["assets"]
files = ["extra/credits.txt"]

[publish]
runtime = "linux-x64"
self_contained = true

[compiler]
format_version = 1`, { title: 'veyra.toml' })}
<h2>Fields</h2>
<table class="doc-table"><thead><tr><th>Key</th><th>Meaning</th></tr></thead><tbody>
<tr><td><code>[project] name</code></td><td>Assembly and executable name. Valid identifiers use letters, digits, <code>_</code>, <code>-</code> or <code>.</code>.</td></tr>
<tr><td><code>version</code>, <code>entry</code></td><td>Project version and optional entry source file.</td></tr>
<tr><td><code>[language] profile</code></td><td>Language profile name; built-in <code>Default</code> unless changed.</td></tr>
<tr><td><code>[build] target</code></td><td><code>executable</code> or <code>library</code>. Libraries cannot be published (<code>VEY5440</code>) or executed (<code>VEY5302</code>).</td></tr>
<tr><td><code>configuration</code></td><td>Default build configuration (<code>Debug</code> or <code>Release</code>). <code>--release</code> selects Release.</td></tr>
<tr><td><code>sources</code></td><td>Directories scanned recursively for <code>.vey</code> files. Defaults to <code>["src"]</code> or the project root.</td></tr>
<tr><td><code>include</code></td><td>Optional extra include directories, matching the classic manifest layout.</td></tr>
<tr><td><code>[dotnet] target_framework</code></td><td>Target framework for generated C#; <code>net10.0</code> is the supported default.</td></tr>
<tr><td><code>[dependencies]</code></td><td>NuGet package IDs mapped to version strings or ranges. Managed by <code>veyra add</code>, <code>remove</code>, <code>restore</code> and <code>update</code>.</td></tr>
<tr><td><code>[packages] sources</code></td><td>Additional or overridden package sources (name to URL/path).</td></tr>
<tr><td><code>[assets] directories</code>, <code>files</code></td><td>Asset folders copied recursively and individual asset files. Keys are relative to each configured root; published copies keep their relative paths.</td></tr>
<tr><td><code>[publish] runtime</code>, <code>self_contained</code></td><td>Defaults for <code>veyra publish</code>. Runtime can be a desktop RID, <code>browser-wasm</code> or <code>all</code>.</td></tr>
<tr><td><code>[compiler] format_version</code></td><td>Compiler format version; must be a positive integer.</td></tr>
</tbody></table>
<h2>Assets</h2>
<p>With <code>directories = ["assets"]</code>, a file at <code>assets/note.txt</code> is embedded as <code>veyra.assets/note.txt</code>, read at runtime with <code>Assets.readText("note.txt")</code>, and emitted under <code>assets/note.txt</code> in a browser publish. A file listed in <code>files</code>, such as <code>extra/credits.txt</code>, keeps the key <code>extra/credits.txt</code>. Paths must be relative, without <code>.</code> or <code>..</code> segments, at runtime.</p>
<h2>Discovery</h2>
<p>Project commands search from the current directory upward for <code>veyra.toml</code> unless <code>--project &lt;dir&gt;</code> is given. From the repository root, <code>veyra serve</code> serves the project found from the current directory; pass <code>--project website</code> when serving the website.</p>`,
  },
  {
    slug: 'packages',
    category: 'Toolchain',
    title: 'Dependencies and package management',
    summary: 'Adding, removing, restoring and searching NuGet packages, the lock file, local package caches, and browser compatibility checks.',
    html: `
<p>Veyra uses NuGet as its package ecosystem. Package resolution, asset selection, transitive dependencies and native asset selection run through Veyra's package manager and are shared by the compiler and the language server.</p>
<h2>Commands</h2>
${cb(`veyra add Raylib-cs
veyra add Raylib-cs@8.1.0
veyra remove Raylib-cs
veyra restore
veyra update
veyra update Raylib-cs
veyra search Raylib`, { title: 'terminal', lang: 'bash' })}
<ul>
  <li><code>veyra add &lt;Package&gt;[@&lt;version&gt;]</code> edits <code>veyra.toml</code>, restores it and rolls back the manifest entry if restore fails (<code>VEY5412</code>).</li>
  <li><code>veyra remove &lt;Package&gt;</code> removes the dependency, deletes its package cache folder and rewrites the lock file (<code>VEY5421</code> when absent).</li>
  <li><code>veyra restore</code> resolves dependencies and writes <code>veyra.lock.json</code> and <code>obj/project.assets.json</code>.</li>
  <li><code>veyra update</code> refreshes version ranges; with a package name it refreshes just that dependency.</li>
  <li><code>veyra search &lt;query&gt;</code> queries the NuGet search service and lists matching package IDs, latest versions and descriptions. Use <code>--take &lt;n&gt;</code> to limit results.</li>
</ul>
<h2>Where files live</h2>
<ul>
  <li><code>veyra.toml</code> — declared dependencies.</li>
  <li><code>veyra.lock.json</code> — resolved graph with exact versions and content hashes.</li>
  <li><code>obj/project.assets.json</code> — compile and runtime assets per target framework, plus native assets per runtime identifier.</li>
  <li><code>packages/&lt;id&gt;/&lt;version&gt;/</code> — extracted package cache under the project folder.</li>
</ul>
<h2>Using packages</h2>
<p>After restore, reference types with <code>import Namespace</code> and <code>using Namespace</code>. The compiler and LSP read .NET metadata directly from restored assemblies; no manually edited references are needed.</p>
<h2>Browser compatibility</h2>
<p>During <code>veyra publish --runtime browser-wasm</code>, Veyra checks selected native assets. Native files for <code>browser-wasm</code> and native-only assets that exist only for other operating systems produce the error <code>VEY5444</code> with the package name and asset path. Managed packages work normally. See <a href="/docs/troubleshooting.html">Troubleshooting</a>.</p>
<div class="callout"><strong>No first-party registry.</strong> Veyra 1.2 does not host packages and does not support package publishing. <a href="/packages.html">The packages page</a> describes the package-discovery foundations and what a secure registry still needs.</div>`,
  },
  {
    slug: 'cli',
    category: 'Toolchain',
    title: 'CLI reference',
    summary: 'All veyra commands and options: project creation, build, run, check, format, dependencies, publish, serve, setup, profiles, dotnet management and lsp.',
    html: `
<p>Run <code>veyra --help</code> for the command list and <code>veyra help &lt;command&gt;</code> for usage. The CLI prints errors as <code>error VEYxxxx: message</code> on stderr and exits with a non-zero status.</p>
<h2>Project commands</h2>
<table class="doc-table"><thead><tr><th>Command</th><th>Description</th></tr></thead><tbody>
<tr><td><code>veyra new &lt;name&gt; [--profile &lt;profile&gt;]</code></td><td>Create a project folder with manifest and source file.</td></tr>
<tr><td><code>veyra init [--profile &lt;profile&gt;]</code></td><td>Add <code>veyra.toml</code> to the current folder.</td></tr>
<tr><td><code>veyra run [file.vey] [--project &lt;dir&gt;] [--profile &lt;p&gt;] [--verbose] [-- args]</code></td><td>Build and run a project or single file; arguments after <code>--</code> reach the program.</td></tr>
<tr><td><code>veyra build [file.vey] [--release] [--project &lt;dir&gt;] [--profile &lt;p&gt;] [-o &lt;dir&gt;] [--verbose]</code></td><td>Compile to an SDK build under <code>build/&lt;configuration&gt;/</code>.</td></tr>
<tr><td><code>veyra check [file.vey] [--project &lt;dir&gt;] [--profile &lt;p&gt;] [--verbose]</code></td><td>Lex, parse and analyze without code generation.</td></tr>
<tr><td><code>veyra clean [--project &lt;dir&gt;]</code></td><td>Remove <code>build/</code> and <code>obj/</code>.</td></tr>
<tr><td><code>veyra transpile [file.vey] [-o &lt;file.cs|dir&gt;]</code></td><td>Print or write generated C#.</td></tr>
<tr><td><code>veyra format [paths...] [--check]</code></td><td>Format <code>.vey</code> files with the active profile; <code>--check</code> fails if changes are needed.</td></tr>
</tbody></table>
<h2>Dependencies</h2>
<p><code>veyra add &lt;Package&gt;[@version]</code>, <code>veyra remove &lt;Package&gt;</code>, <code>veyra restore</code>, <code>veyra update [Package]</code>, <code>veyra search &lt;query&gt; [--take &lt;n&gt;]</code>. See <a href="/docs/packages.html">Dependencies</a>.</p>
<h2>Build and publish</h2>
${cb(`veyra publish [--runtime <rid|all|browser-wasm>] [--project <dir>] [--self-contained [true|false]] [--framework-dependent] [--single-file] [--aot] [--verbose] [-o <dir>]`, { title: 'usage', lang: 'text' })}
<ul>
  <li>Desktop runtime identifiers: <code>win-x64</code>, <code>win-x86</code>, <code>win-arm64</code>, <code>linux-x64</code>, <code>linux-arm64</code>, <code>linux-musl-x64</code>, <code>linux-musl-arm64</code>, <code>linux-arm</code>, <code>osx-x64</code>, <code>osx-arm64</code>. <code>all</code> publishes the six release targets (win-x64, win-arm64, linux-x64, linux-arm64, osx-x64, osx-arm64) under <code>publish/&lt;rid&gt;/</code>.</li>
  <li><code>browser-wasm</code> runs the browser WebAssembly publish and writes <code>publish/browser-wasm/</code>.</li>
  <li>Defaults: publishing a runtime identifier is self-contained unless <code>--framework-dependent</code> or <code>--self-contained false</code> is passed. <code>--single-file</code> and <code>--aot</code> apply to desktop targets only and are rejected for <code>browser-wasm</code> with <code>VEY5443</code>.</li>
  <li><code>-o/--output</code> changes the output folder. For <code>--runtime all</code>, runtime subfolders are created inside it.</li>
</ul>
<h2>Local browser server</h2>
${cb(`veyra serve [--port <1-65535>] [--output <dir>] [--project <dir>]`, { title: 'usage', lang: 'text' })}
<p>Serves <code>publish/browser-wasm/</code> on <code>http://127.0.0.1:8080/</code> by default. It binds loopback only, sends correct MIME types (including <code>application/wasm</code>), rejects path traversal, reports the URL, and shuts down cleanly on Ctrl+C. <code>--project</code> selects a Veyra project; <code>--output</code> serves another published folder (useful for the website). Errors: <code>VEY5452</code> when <code>index.html</code> is missing, <code>VEY5453</code> for invalid port or bind failure.</p>
<h2>Running programs and console input</h2>
<p><code>veyra run [--project &lt;dir&gt;] [--profile &lt;name&gt;]</code> compiles and runs the project executable. With <code>using std.io</code>, <code>input("...")</code> prints its prompt and reads a full line from standard input, so scripts can pipe input or people can type in a terminal. Invalid typed input and EOF fail with an error instead of a default value.</p>
<h2>Editor setup</h2>
<p><code>veyra setup vscode</code> writes VS Code configuration for the project; <code>veyra setup zed</code> writes Zed configuration. <code>veyra lsp [--stdio]</code> starts the language server; <code>veyra lsp --version</code> prints its version.</p>
<h2>Profiles</h2>
<p><code>veyra profile list</code>, <code>install &lt;name|file.langdef&gt;</code>, <code>create &lt;name&gt; [--extends &lt;base&gt;]</code>, <code>use &lt;name&gt;</code>. See <a href="/docs/attributes.html">Attributes and features</a> for supported syntax.</p>
<h2>Managed .NET SDK</h2>
<p><code>veyra dotnet install [version]</code>, <code>path</code>, <code>bin --file|--folder</code>, <code>remove</code>, <code>list</code>, <code>info [--project &lt;dir&gt;]</code>, <code>use &lt;version&gt;</code>, <code>detect</code>. Veyra can use a managed SDK or an installed .NET 10 SDK on <code>PATH</code> or <code>DOTNET_ROOT</code>.</p>`,
  },
  {
    slug: 'compiler',
    category: 'Toolchain',
    title: 'Compiler behavior',
    summary: 'The compilation pipeline from lexer to C# and .NET build, caching, profiles, generated code and what check/transpile expose.',
    html: `
<p>Veyra compiles <code>.vey</code> source to C# and builds the result with the .NET 10 SDK. The same frontend runs in the CLI, the language server and the WebAssembly Playground engine.</p>
<h2>Pipeline</h2>
<pre class="code" tabindex="0"><code>source files
  → Veyra.Lexer      tokens, literals, interpolation parts
  → Veyra.Parser     syntax tree with spans (brace or layout profile)
  → Veyra.Semantics  symbols, types, metadata, diagnostics
  → Veyra.IR         canonical intermediate representation
  → Veyra.CodeGen    generated C# (single compilation unit per project)
  → .NET SDK build / publish</code></pre>
<h2>Diagnostics first</h2>
<p>Lexer, parser and semantic errors are collected and printed before any build starts. Compilation stops when errors exist; warnings do not block the build. <code>veyra check</code> runs only the frontend and prints <code>Check passed: N file(s), no errors.</code> on success. <code>veyra transpile</code> stops after code generation and prints or writes the C# source.</p>
<h2>Inputs and ordering</h2>
<p>Project sources are all <code>.vey</code> files under the configured source directories, ordered deterministically by path. Declarations are collected globally before bodies are analyzed, so functions and types can reference each other regardless of file order. Duplicate top-level declarations are diagnosed.</p>
<h2>Caching</h2>
<p>The CLI caches per-file lexer/parser results in the build cache and reports reuse with <code>--verbose</code> (<code>Compilation reused from cache</code>, changed and reused file counts). Changing the profile, manifest, dependencies or any source file invalidates the affected entries.</p>
<h2>Language profiles</h2>
<p>Profiles select syntax styles: brace-based or indentation-based blocks, variable declaration templates and keyword roles. <code>Default</code> is built in and cannot be replaced. Custom profiles are installed as <code>.langdef</code> files and selected with <code>[language] profile</code> or <code>--profile</code>. Invalid profile definitions report <code>VEY41xx</code>/<code>VEY42xx</code> diagnostics.</p>
<h2>Generated code</h2>
<p>Generated C# uses the global namespace with runtime helpers such as <code>global::Veyra.Runtime.Std</code>, <code>global::Veyra.Std.Math</code>, <code>global::VeyraList&lt;T&gt;</code> and direct .NET calls such as <code>global::System.Console.WriteLine</code>. Veyra runtime assemblies are referenced automatically. The generated project targets the manifest's <code>target_framework</code> and includes resolved packages and embedded assets.</p>
<h2>Browser target</h2>
<p>For <code>browser-wasm</code>, the generated C# is compiled inside a <code>Microsoft.NET.Sdk.BlazorWebAssembly</code> project with a generated browser entry point, JavaScript interop bridge and static host files. See <a href="/docs/browser-wasm.html">Browser WebAssembly</a>.</p>`,
  },
  {
    slug: 'diagnostics',
    category: 'Toolchain',
    title: 'Error diagnostics',
    summary: 'Diagnostic format, severity, source spans and the VEY code families for lexer, parser, semantics, profiles, packages, CLI, browser publishing and serving.',
    html: `
<p>Diagnostics are structured objects with a code, severity, message and source span. The CLI prints them as:</p>
${cb(`src/main.vey:4:12: error VEY2003: Expected keyword 'fn', found 'function'.`, { title: 'example', lang: 'text' })}
<p>Locations are 1-based line and column numbers and refer to the original <code>.vey</code> source, not generated C#. The LSP and Playground convert the same spans into editor ranges. Warnings use <code>warning VEYxxxx</code> and do not fail a build.</p>
<h2>Code families</h2>
<table class="doc-table"><thead><tr><th>Range</th><th>Area</th><th>Examples</th></tr></thead><tbody>
<tr><td><code>VEY1xxx</code></td><td>Lexer</td><td>Unexpected characters, unterminated strings or comments, invalid literals.</td></tr>
<tr><td><code>VEY2xxx</code></td><td>Parser</td><td><code>VEY2001</code>–<code>VEY2105</code> syntax errors; <code>VEY2006</code>/<code>2007</code>/<code>2008</code> import attribute errors; <code>VEY2112</code> duplicate switch default; <code>VEY2114</code> try without catch/finally.</td></tr>
<tr><td><code>VEY3xxx</code></td><td>Semantic analysis</td><td>Unknown names, type mismatches, bad calls, invalid member access, <code>VEY3005</code> assignment to a constant, <code>VEY3061</code> break/continue outside a loop.</td></tr>
<tr><td><code>VEY41xx</code>, <code>VEY42xx</code></td><td>Profiles</td><td>Invalid variable templates, keyword roles, profile names, inheritance and diagnostics in <code>.langdef</code> files.</td></tr>
<tr><td><code>VEY5xxx</code></td><td>Toolchain and CLI</td><td>Manifest, package, build, publish, serve, setup and dotnet management errors.</td></tr>
</tbody></table>
<h2>Common toolchain codes</h2>
<table class="doc-table"><thead><tr><th>Code</th><th>Meaning and fix</th></tr></thead><tbody>
<tr><td><code>VEY5001</code>, <code>VEY5003</code></td><td>Unknown command or option. Run <code>veyra --help</code> or <code>veyra help &lt;command&gt;</code>.</td></tr>
<tr><td><code>VEY5101</code>–<code>VEY5105</code></td><td>TOML manifest syntax errors. The message includes the line.</td></tr>
<tr><td><code>VEY5200</code></td><td>No <code>veyra.toml</code> found. Run inside a project or pass <code>--project</code>.</td></tr>
<tr><td><code>VEY5301</code>, <code>VEY5441</code></td><td>Build or publish failed in the .NET SDK. Read the SDK output above the error.</td></tr>
<tr><td><code>VEY5442</code></td><td>Unsupported runtime identifier. Use a listed desktop RID, <code>browser-wasm</code> or <code>all</code>.</td></tr>
<tr><td><code>VEY5443</code></td><td>Conflicting publish options (<code>--single-file</code>/<code>--aot</code> on browser-wasm, conflicting self-contained flags).</td></tr>
<tr><td><code>VEY5444</code></td><td>Native dependency is not compatible with browser-wasm (native archive or header import). Remove the dependency for browser builds or use JavaScript interop.</td></tr>
<tr><td><code>VEY5401</code>, <code>VEY5402</code>, <code>VEY5403</code>, <code>VEY5412</code></td><td>Package restore failed, dependency conflict, missing restored file, or package not added.</td></tr>
<tr><td><code>VEY5452</code></td><td>Browser output folder missing or has no <code>index.html</code>. Run <code>veyra publish --runtime browser-wasm</code>.</td></tr>
<tr><td><code>VEY5453</code></td><td>Invalid port or address already in use. Pick another port with <code>--port</code>.</td></tr>
<tr><td><code>VEY5501</code>–<code>VEY5516</code></td><td>Managed .NET SDK installation and selection errors.</td></tr>
</tbody></table>
<h2>Runtime errors</h2>
<p>Runtime failures from Veyra operations (index out of range, missing dictionary key, failed file operation, failed JavaScript call) throw <code>VeyraError</code> and can be caught with <code>try</code>/<code>catch (Error err)</code>. Uncaught runtime errors terminate the program with a non-zero exit code and a message on stderr.</p>`,
  },
  {
    slug: 'dotnet-interop',
    category: '.NET & targets',
    title: '.NET interoperability',
    summary: 'Importing .NET namespaces, calling static and instance APIs, constructors, enums, properties, NuGet packages, and safety limits.',
    html: `
<p>Veyra programs compile to C# and can use .NET types directly. The semantic analyzer resolves imported namespaces against .NET reference assemblies, restored NuGet package metadata and (in the Playground) embedded reference images.</p>
<h2>Importing namespaces</h2>
${cb(`import std
import System
import System.Collections.Generic
using System

fn main() {
    Console.WriteLine("Hello from .NET")
    Console.WriteLine("max=" + toString(Math.Max(10, 42)))
}`)}
<p><code>import System</code> makes the namespace available under its full name. <code>using System</code> brings its types into unqualified scope, so <code>Console</code> works without the prefix.</p>
<h2>Constructors and objects</h2>
<p>Create instances with <code>new Type(args)</code>. Call instance methods and read or write properties with dot syntax. Local variables holding .NET objects are inferred automatically.</p>
${cb(`import std
import System
using System
using System.Text

fn main() {
    builder = new StringBuilder()
    builder.Append("Veyra ")
    builder.AppendLine("on .NET")
    Console.Write(builder.ToString())
    print("length=" + toString(builder.Length))
}`)}
<h2>Overloads and conversions</h2>
<p>Method overloads are resolved from argument types using metadata signatures. Numeric literals adapt to overloads (<code>int</code>, <code>long</code>, <code>double</code>), and <code>toString(value)</code> formats results when concatenating with strings. Where a Veyra value must convert to a specific .NET type, prefer an explicit .NET conversion method such as <code>Convert.ToInt32</code>.</p>
<h2>Enums and structs</h2>
<p>.NET enums are accessed as <code>Type.Member</code> and can be matched in <code>match</code>/<code>switch</code>. .NET structs are constructed with <code>new Struct(args)</code> when a constructor exists. Static classes such as <code>Math</code> and <code>Console</code> need no instance.</p>
<h2>Packages</h2>
<p>Add NuGet packages with <code>veyra add</code>. Restored assemblies become reference metadata for both the compiler and the language server. Public types from a package are imported by namespace just like framework types.</p>
${cb(`veyra add Raylib-cs
veyra restore`, { title: 'terminal', lang: 'bash' })}
<div class="callout warn"><strong>Browser target.</strong> Only managed .NET assemblies work in <code>browser-wasm</code>. Packages with native runtime files are rejected with <code>VEY5444</code>.</div>
<h2>Playground subset</h2>
<p>The Playground has embedded metadata for a curated set of safe .NET APIs: <code>System.Console</code> Write/WriteLine, <code>System.Math</code>, <code>System.String</code> static and instance helpers, <code>System.Char</code>, <code>System.Convert</code>, numeric <code>Parse</code> methods, and <code>System.Text.StringBuilder</code> construction, <code>Append</code>, <code>AppendLine</code> and <code>ToString</code>. Other .NET types or methods report a clear Playground limitation error. See <a href="/docs/playground.html">Playground</a>.</p>`,
  },
  {
    slug: 'publishing',
    category: '.NET & targets',
    title: 'Cross-platform publishing',
    summary: 'Publishing desktop applications for Windows, Linux and macOS, self-contained and framework-dependent modes, single-file, Native AOT, batch publishing and output layout.',
    html: `
<p><code>veyra publish</code> compiles the project in Release configuration and invokes the .NET SDK publish pipeline for the selected runtime identifier. Veyra wraps the official SDK rather than replacing it.</p>
<h2>Runtime identifiers</h2>
<table class="doc-table"><thead><tr><th>Platform</th><th>RIDs</th><th>Release asset target</th></tr></thead><tbody>
<tr><td>Windows</td><td><code>win-x64</code>, <code>win-x86</code>, <code>win-arm64</code></td><td><code>win-x64</code>, <code>win-arm64</code></td></tr>
<tr><td>Linux</td><td><code>linux-x64</code>, <code>linux-arm64</code>, <code>linux-musl-x64</code>, <code>linux-musl-arm64</code>, <code>linux-arm</code></td><td><code>linux-x64</code>, <code>linux-arm64</code></td></tr>
<tr><td>macOS</td><td><code>osx-x64</code>, <code>osx-arm64</code></td><td><code>osx-x64</code>, <code>osx-arm64</code></td></tr>
<tr><td>Browser</td><td><code>browser-wasm</code></td><td>Source target; no native CLI archive.</td></tr>
</tbody></table>
<h2>Options</h2>
${cb(`# Self-contained executable for Linux x64
veyra publish --runtime linux-x64

# Framework-dependent build
veyra publish --runtime linux-x64 --framework-dependent

# Single-file executable
veyra publish --runtime win-x64 --single-file

# Native AOT (requires matching native toolchain)
veyra publish --runtime linux-x64 --aot

# All six release targets
veyra publish --runtime all

# Browser WebAssembly
veyra publish --runtime browser-wasm

# Custom output folder
veyra publish --runtime osx-arm64 -o dist/mac`, { title: 'terminal', lang: 'bash' })}
<p>Publishing a runtime identifier defaults to self-contained. The default output is <code>publish/&lt;rid&gt;/</code>, or <code>publish/</code> for a portable build with no runtime identifier. <code>--runtime all</code> writes each RID into <code>publish/&lt;rid&gt;/</code> and reports a per-runtime summary. Output includes the host executable, application assemblies, runtime files when self-contained, and resolved native libraries from packages.</p>
<h2>Native libraries</h2>
<p>Packages such as Raylib-cs carry native assets per runtime; the SDK copies the selected native library to the publish directory. Adding <code>import "header.h" @link("library")</code> links a native library during the SDK build. Both work on desktop targets; both are rejected for browser-wasm.</p>
<h2>Manifest defaults</h2>
<p>Set <code>[publish] runtime</code> and <code>self_contained</code> in <code>veyra.toml</code> to choose defaults. Command-line flags override them. Invalid values are reported as <code>VEY5442</code> or <code>VEY5443</code> before the SDK runs.</p>
<h2>Requirements</h2>
<ul>
  <li>.NET 10 SDK available to Veyra (<code>veyra dotnet detect</code>).</li>
  <li>For Native AOT: the platform C toolchain required by .NET.</li>
  <li>For browser-wasm: the official <code>wasm-tools</code> workload.</li>
</ul>`,
  },
  {
    slug: 'browser-wasm',
    category: '.NET & targets',
    title: 'Browser WebAssembly',
    summary: 'Real .NET WebAssembly publishing with veyra publish --runtime browser-wasm, output structure, assets, veyra serve, hosting, limits and diagnostics.',
    badge: 'New in 1.2',
    html: `
<p><code>veyra publish --runtime browser-wasm</code> publishes a Veyra project as a browser application using the official .NET WebAssembly tooling. Veyra generates a browser entry point and host page, compiles the Veyra program through C# and the .NET WebAssembly SDK, and copies the published static files into <code>publish/browser-wasm/</code>.</p>
<h2>Prerequisites</h2>
${cb(`dotnet workload install wasm-tools
dotnet workload list
veyra --version`, { title: 'terminal', lang: 'bash' })}
<p>Use the .NET 10 SDK that Veyra uses (<code>veyra dotnet info</code>). The workload installs the WebAssembly runtime packs and the Blazor WebAssembly SDK that Veyra uses as the .NET hosting model; no Blazor components are generated.</p>
<h2>Publish and serve</h2>
${cb(`veyra publish --runtime browser-wasm
veyra serve
veyra serve --port 8080`, { title: 'terminal', lang: 'bash', terminal: `Publishing HelloBrowser for browser-wasm...\nPublished HelloBrowser (browser-wasm, browser WebAssembly) -> publish/browser-wasm/index.html\nServing .../publish/browser-wasm at http://127.0.0.1:8080/\nLoopback only. Press Ctrl+C to stop.` })}
<h2>Output structure</h2>
<pre class="code" tabindex="0"><code>publish/
└── browser-wasm/
    ├── index.html          host page
    ├── app.js              host script + JavaScript functions object
    ├── app.css             host styles
    ├── _framework/         .NET WebAssembly runtime, assemblies, dotnet.js, boot files
    └── assets/             project assets at their relative paths (when assets exist)</code></pre>
<p>The exact files in <code>_framework/</code> come from the .NET SDK publish and include precompressed <code>.br</code>/<code>.gz</code> variants when produced. Directory names follow the real SDK output; Veyra does not create placeholder runtime files.</p>
<h2>What the generated host does</h2>
<p><code>index.html</code> loads <code>app.css</code>, shows the application title and loads <code>app.js</code> as a module. <code>app.js</code> imports <code>./_framework/dotnet.js</code>, creates the .NET runtime, obtains the <code>VeyraBrowserExports</code> assembly exports, configures the interop bridge, exports <code>window.VeyraApp.call(functionName, ...args)</code>, runs the entry point and redirects <code>Console</code> output to the page and browser console.</p>
<h2>JavaScript interop</h2>
<p>Veyra calls JavaScript functions defined in the <code>functions</code> object in <code>app.js</code> through <code>std.browser</code>. JavaScript calls exported Veyra functions through <code>window.VeyraApp.call</code>. Full details and examples are in <a href="/docs/javascript-interop.html">JavaScript interop</a>.</p>
<h2>Assets in the browser</h2>
<p>Files in <code>[assets] directories</code> and <code>[assets] files</code> are embedded in the application assembly as <code>veyra.assets/&lt;key&gt;</code> and copied into <code>publish/browser-wasm/assets/&lt;key&gt;</code>. The existing Veyra API reads them without a filesystem:</p>
${cb(`import std

fn main() {
    if Assets.exists("note.txt") {
        print(Assets.readText("note.txt"))
    }
    bytes = Assets.readBytes("data.bin")
    print("first byte=" + toString(bytes[0]))
}`)}
<div class="callout warn"><strong>Filesystem limits.</strong> Browsers do not expose a general writable filesystem to WebAssembly. <code>Assets.readText</code> and <code>Assets.readBytes</code> work from embedded resources. <code>Assets.load(path)</code> extracts to a local file path and is desktop-only; <code>std.io</code>, <code>std.env</code> and <code>std.json</code> are not supported in browser-wasm in 1.2. Use JavaScript interop and the browser's own APIs for storage or downloads.</div>
<h2>Dependency validation</h2>
<p>Before publishing, Veyra checks restored native assets and native header imports:</p>
<ul>
  <li>Native files selected for <code>browser-wasm</code> (for example a package's <code>runtimes/browser-wasm/native</code> library) report <code>VEY5444</code>.</li>
  <li>Packages whose native files exist only for desktop runtimes report <code>VEY5444</code>, because native code is not available in the browser.</li>
  <li>Native header imports with <code>@link</code> report <code>VEY5444</code>.</li>
</ul>
<p>Managed packages, including packages that only contain .NET assemblies, are used normally. The check is generic and does not special-case any package name. For Raylib-cs, native assets trigger <code>VEY5444</code>; use JavaScript interop or a managed library for browser builds.</p>
<h2>Hosting</h2>
<p>To host the output on any static web server, upload the contents of <code>publish/browser-wasm/</code>, serve <code>.wasm</code> as <code>application/wasm</code>, and serve <code>index.html</code> for the directory root. If you configure response compression, precompressed <code>.br</code>/<code>.gz</code> files can be served directly.</p>
<h2>Limits in 1.2</h2>
<ul>
  <li>No native package libraries; managed .NET and JavaScript interop only.</li>
  <li>No Veyra threads or blocking <code>sleep</code>; use asynchronous JavaScript calls.</li>
  <li>No writable local filesystem; embedded assets are read-only.</li>
  <li><code>--single-file</code> and <code>--aot</code> are not supported for browser-wasm (<code>VEY5443</code>).</li>
  <li>Console output appears on the page and in the browser developer console.</li>
</ul>`,
  },
  {
    slug: 'javascript-interop',
    category: '.NET & targets',
    title: 'JavaScript interop',
    summary: 'Calling JavaScript from Veyra with std.browser, typed helpers, asynchronous calls, calling Veyra from JavaScript and error handling.',
    badge: 'New in 1.2',
    html: `
<p>Browser applications communicate through <code>std.browser</code> on the Veyra side and <code>window.VeyraApp</code> on the JavaScript side. The bridge uses the official .NET WebAssembly JavaScript interop infrastructure (<code>IJSRuntime</code>/<code>dotnet.js</code> exports) rather than a custom runtime hack. Desktop builds keep the API at compile time but throw an actionable error if called outside <code>browser-wasm</code>.</p>
<div class="callout"><strong>Isolation.</strong> <code>std.browser</code> lives in the <code>Veyra.Runtime</code> package and is only wired by the generated browser entry point. Desktop projects acquire no browser dependency.</div>
<h2>Defining JavaScript functions</h2>
<p>Edit <code>app.js</code> in the published folder. The host creates a <code>functions</code> object:</p>
${cb(`const functions = {
  greet: (name) => \`Hello, \${name ?? 'world'}!\`,
  add: (a, b) => Number(a) + Number(b),
  platform: () => navigator.userAgent,
  echo: (...args) => args,
  fetchMessage: async () => await Promise.resolve("ready"),
};`, { title: 'app.js' })}
<p>Veyra calls functions by name with a JSON array of arguments. JavaScript functions can be synchronous or return a Promise.</p>
<h2>Calling JavaScript from Veyra</h2>
<table class="doc-table"><thead><tr><th>Veyra API</th><th>Returns</th><th>Use</th></tr></thead><tbody>
<tr><td><code>std.browser.call(name)</code></td><td><code>string</code></td><td>Call with no arguments; returns JSON text.</td></tr>
<tr><td><code>std.browser.call(name, argsJson)</code></td><td><code>string</code></td><td>Call with JSON array text; returns JSON text.</td></tr>
<tr><td><code>std.browser.callText(name[, argsJson])</code></td><td><code>string</code></td><td>Unquotes a JSON string result.</td></tr>
<tr><td><code>std.browser.callBool(name, argsJson)</code></td><td><code>bool</code></td><td>Converts result to bool.</td></tr>
<tr><td><code>std.browser.callNumber(name, argsJson)</code></td><td><code>double</code></td><td>Converts result to a number.</td></tr>
<tr><td><code>std.browser.callInt(name, argsJson)</code></td><td><code>int</code></td><td>Converts result to a 32-bit integer.</td></tr>
<tr><td><code>std.browser.callAsync(name, argsJson, callback)</code></td><td>void</td><td>Starts an async call; invokes the named Veyra function with the JSON outcome.</td></tr>
</tbody></table>
${cb(`import std
import std.text
import std.browser

fn main() {
    print(std.browser.callText("greet", "[\\"Veyra\\"]"))
    print("2 + 3 = " + toString(std.browser.callInt("add", "[2, 3]")))
    platform = std.browser.callText("platform")
    print("platform starts: " + std.text.substring(platform, 0, 1))
}`, { title: 'src/main.vey' })}
<h2>Asynchronous calls</h2>
<p>Calling an async JavaScript function with a synchronous helper reports an error that tells you to use <code>callAsync</code>. <code>callAsync</code> returns immediately and schedules the callback on the .NET runtime. The callback receives one string argument containing a JSON object:</p>
<ul>
  <li>Success: <code>{"ok":true,"value":&lt;result&gt;}</code></li>
  <li>Failure: <code>{"ok":false,"error":"message"}</code></li>
</ul>
${cb(`import std
import std.browser

fn onMessage(resultJson: string) {
    print("async result: " + resultJson)
}

fn main() {
    print("starting async call")
    std.browser.callAsync("fetchMessage", "[]", "onMessage")
}`, { title: 'src/main.vey' })}
<p>The callback must be a top-level or static function that takes one <code>string</code> parameter. The browser page keeps running while the promise settles; the demo host logs the callback output to the page console panel.</p>
<h2>Calling Veyra from JavaScript</h2>
<p>Top-level functions whose parameters and return type are primitives, strings or JSON-serializable <code>dynamic</code> values are exported automatically. Call them after startup with:</p>
${cb(`const result = await window.VeyraApp.call("add", 10, 32);
console.log(result); // 42`, { title: 'browser console' })}
<p>Exported functions must be synchronous, have supported parameter types (<code>int</code>, <code>long</code>, <code>double</code>, <code>float</code>, <code>bool</code>, <code>string</code>, <code>dynamic</code>, <code>char</code>) and a supported or void return type. Unsupported signatures are skipped and reported by the publish command. <code>main</code> is the program entry point, not a JS-callable export.</p>
<h2>Error handling</h2>
<p>Missing functions, JavaScript exceptions and rejected promises become catchable Veyra errors when thrown synchronously (<code>catch (Error err)</code>), and <code>{"ok":false,"error":...}</code> for async callbacks. Calling interop helpers on a desktop build throws a <code>VeyraError</code> explaining that <code>browser-wasm</code> is required. A Promise result passed to a synchronous helper throws an error telling you to use <code>callAsync</code>.</p>
<h2>Limits</h2>
<ul>
  <li>Arguments are passed as a JSON array; functions and DOM nodes cannot be passed as arguments or returned. Use strings, numbers, booleans, arrays, objects and null.</li>
  <li>Synchronous calls block the browser main thread while JavaScript runs; keep them short. Use <code>callAsync</code> for network, timers and other waiting work.</li>
  <li>Do not call blocking .NET waits on the browser main thread.</li>
</ul>`,
  },
  {
    slug: 'editors',
    category: 'Guides',
    title: 'LSP and editor integration',
    summary: 'The standalone Veyra language server, VS Code extension features and installation, Zed extension source status, and editor setup commands.',
    html: `
<h2>Language server</h2>
<p><code>veyra lsp</code> starts the Veyra language server over stdin/stdout using the Language Server Protocol. Protocol messages go to stdout only; logs and diagnostics go to stderr. <code>veyra lsp --version</code> prints <code>Veyra Language Server 1.2.1</code>.</p>
<p>The server shares the compiler frontend and package manager, so it understands project manifests, restored NuGet metadata, profiles and source folders.</p>
<h2>Capabilities</h2>
<ul>
  <li>Diagnostics with Veyra codes and source ranges as you edit or save.</li>
  <li>Completion, including dependency-aware .NET members from restored packages.</li>
  <li>Hover information and signature help.</li>
  <li>Go to definition, find references, document symbols and rename.</li>
  <li>Document formatting using the active Veyra profile.</li>
</ul>
<h2>VS Code</h2>
<p>Install the packaged extension <code>veyra-language-1.2.1.vsix</code> from the <a href="/downloads.html">Downloads page</a>:</p>
${cb(`code --install-extension veyra-language-1.2.1.vsix`, { title: 'terminal', lang: 'bash' })}
<p>The extension registers <code>.vey</code> files, launches <code>veyra lsp</code>, and enables automatic completion suggestions for Veyra files. Run <code>veyra setup vscode</code> inside a project to write recommended workspace configuration. The extension source lives in <code>editors/vscode</code> in the repository.</p>
<h2>Zed</h2>
<div class="callout warn"><strong>Release status: source available, registry publication not yet complete.</strong> The Zed extension in <code>editors/zed</code> provides a Tree-sitter grammar, syntax highlighting, outline and LSP startup via <code>veyra lsp</code>. The Zed extension registry requires a pinned grammar commit and a separate repository; until that submission is approved, install it as a development extension:</div>
${cb(`git clone https://github.com/Sheldevv/Veyra
# In Zed: Extensions → Install Dev Extension → choose Veyra/editors/zed
# Ensure the veyra CLI is on PATH
veyra setup zed`, { title: 'terminal', lang: 'bash' })}
<p>Zed invokes the grammar's tree-sitter queries for highlighting and uses the extension's language server adapter. Run <code>veyra setup zed</code> inside a project to write project-local Zed settings.</p>
<h2>Playground editor</h2>
<p>The website Playground embeds a CodeMirror 6 editor with Veyra highlighting, line numbers, diagnostics, completion and hover, driven by the WebAssembly compiler engine. It needs no installation; see <a href="/docs/playground.html">Playground</a>.</p>`,
  },
  {
    slug: 'playground',
    category: 'Guides',
    title: 'Playground',
    summary: 'How the browser Playground executes real Veyra code, what the editor supports, isolation and limits, supported language and library subset, and sharing.',
    badge: 'New in 1.2',
    html: `
<p>The official <a href="/playground.html">Veyra Playground</a> runs real Veyra code in your browser without installing anything. The Veyra lexer, parser, semantic analyzer and IR builder are compiled to .NET WebAssembly and execute inside a dedicated Web Worker; a managed IR interpreter executes the canonical IR.</p>
<div class="callout"><strong>Not a simulation.</strong> Programs are not translated to JavaScript. Compiler diagnostics are the real VEY diagnostics, and execution follows the same canonical IR that native builds generate from.</div>
<h2>Architecture</h2>
<pre class="code" tabindex="0"><code>CodeMirror editor (page)
  │ postMessage { id, cmd: "compile" | "run" | "runWithInputs", source, inputs }
  ▼
Module Web Worker ── dotnet.js ── VeyraPlayground WebAssembly
                                    ├─ Veyra lexer / parser / semantics / IR
                                    ├─ embedded Veyra.Runtime + reference metadata
                                    └─ IR interpreter (output, errors, limits)</code></pre>
<ul>
  <li><code>compile</code> returns diagnostics and top-level function signatures for the editor.</li>
  <li><code>run</code> and <code>runWithInputs</code> compile and execute, returning console output, runtime errors, diagnostics, or an <code>inputRequested</code> pause with the prompt and partial output as JSON.</li>
  <li>The first load downloads the WebAssembly engine from the same site. Later runs reuse the loaded Worker.</li>
</ul>
<h2>Editor features</h2>
<ul>
  <li>Veyra syntax highlighting, line numbers, bracket matching, folding, undo/redo, indentation and search, including 1.2.1 keywords, types and operators.</li>
  <li>Inline diagnostics from the real compiler, plus a diagnostics list with line/column, VEY code, message and click-to-jump.</li>
  <li>Completion for keywords, types, built-ins, standard modules and top-level functions in the current program.</li>
  <li>Hover information for keywords and declared functions.</li>
  <li>Dark and light themes (follows the site theme toggle), split or stacked layout, adjustable pane split.</li>
</ul>
<h2>Controls</h2>
<ul>
  <li><b>Run</b> (or Ctrl/Cmd+Enter) compiles and runs the current code.</li>
  <li><b>Stop</b> terminates the Worker immediately; the next run starts a fresh Worker.</li>
  <li><b>Clear output</b> empties the console pane.</li>
  <li><b>Reset</b> restores the selected example.</li>
  <li><b>Copy code</b> copies the editor contents; <b>Share</b> copies a URL containing the code in the query string.</li>
  <li><b>Example</b> selects a built-in program: Hello World, Interactive input, Variables &amp; functions, Collections &amp; lambdas, Classes &amp; structs, .NET interop and a Browser-ready app.</li>
</ul>
<h2>Interactive input</h2>
<p><code>std.io.input()</code> works in the Playground without changing the Veyra source. When a program calls <code>input()</code>, the worker returns an input request containing the prompt and the output produced so far. The page shows the prompt and an input field below the console. Submitting a value appends it to the collected inputs and resumes the program with the requested input; the final output is the complete transcript. Repeated requests in one program each show the field again. Invalid numeric or boolean input and EOF produce the same errors as desktop builds.</p>
<div class="callout"><strong>Replay limitation.</strong> Browser execution is deterministic replay: each submission re-runs the program from the start with the collected input lines. This supports the console-only Playground safely, but any external side effect in code before an <code>input()</code> call would happen again on each submission. Desktop builds read the terminal directly and do not replay.</div>
<p>Shared links encode the source in <code>?code=</code> using base64url. Nothing is stored on a server.</p>
<h2>Supported subset</h2>
<p>The Playground supports the full core language: variables, functions, variadic parameters, control flow, native ranges, exponentiation, classes, inheritance, structs, enums, match/switch, try/catch/finally and throw, lambdas, lists, sets, dictionaries, string interpolation, <code>decimal</code>/<code>number</code>, <code>import std</code>, and the <code>std.text</code>, <code>std.math</code>, <code>std.collections</code> and <code>std.io.input()</code> APIs. Safe <code>System</code> interop is available for <code>Console</code> (Write/WriteLine), <code>Math</code>, <code>String</code> (static and instance helpers), <code>Char</code>, <code>Convert</code>, numeric <code>Parse</code> methods and <code>StringBuilder</code> (constructor, Append, AppendLine, ToString).</p>
<h2>Unavailable in the Playground</h2>
<p>These produce clear diagnostics instead of failing silently:</p>
<ul>
  <li><code>std.io</code> filesystem and stream functions — no real filesystem in the browser sandbox. (Console <code>std.io.input()</code> is supported.)</li>
  <li><code>std.json</code> — not enabled in the Playground interpreter in 1.2.1.</li>
  <li><code>std.browser</code> — the Playground does not expose the website's JavaScript context to user code.</li>
  <li><code>std.env</code> and <code>std.time</code> sleep/timers — desktop-only environment access.</li>
  <li>Native header imports, NuGet packages and arbitrary .NET types outside the curated metadata set.</li>
  <li>Legacy <code>import std</code> <code>readLine()</code> — use <code>using std.io</code> and <code>input()</code> for interactive input in the Playground.</li>
</ul>
<h2>Isolation and resource limits</h2>
<ul>
  <li><b>Worker isolation:</b> user code runs in a separate Worker, never in the page's JavaScript context. Long-running or stopped programs are terminated by terminating the Worker.</li>
  <li><b>Step budget:</b> 4,000,000 interpreted IR steps, then execution stops with a limit error.</li>
  <li><b>Interpreted time limit:</b> 4 seconds of execution time, plus a 6.5-second UI timeout that terminates the Worker if it does not respond.</li>
  <li><b>Call depth:</b> recursion is limited to 400 frames.</li>
  <li><b>Output limit:</b> console output is capped at 200,000 characters, so a program cannot exhaust page memory.</li>
  <li><b>No network or storage access</b> from user code.</li>
</ul>
<h2>Differences from desktop builds</h2>
<p>Programs that run in the Playground produce the same results for the supported subset, but the Playground does not run the C# code generator or the .NET runtime directly; it interprets Veyra IR. Native libraries, desktop APIs and full package interop require the CLI. Use the Playground to learn and test language logic, then download Veyra to build and publish real applications. The Browser-ready example in the Playground also publishes unchanged with <code>veyra publish --runtime browser-wasm</code>.</p>`,
  },
  {
    slug: 'troubleshooting',
    category: 'Guides',
    title: 'Troubleshooting',
    summary: 'Fixes for common problems: missing .NET SDK, workload errors, browser publish failures, VEY5444 native dependencies, serve errors, package restore, LSP startup and Playground limits.',
    html: `
<h2>The CLI cannot find .NET</h2>
<p><code>VEY5514: No .NET SDK was detected on PATH or DOTNET_ROOT</code> means Veyra has no SDK to compile with. Install .NET 10 and ensure <code>dotnet --version</code> works, or let Veyra manage one:</p>
${cb(`veyra dotnet install
veyra dotnet detect
veyra dotnet info`, { title: 'terminal', lang: 'bash' })}
<h2>Browser publish fails asking for a workload</h2>
<p><code>veyra publish --runtime browser-wasm</code> needs the official <code>wasm-tools</code> workload in the SDK Veyra uses. Install it with the same dotnet host reported by <code>veyra dotnet info</code>:</p>
${cb(`dotnet workload install wasm-tools
dotnet workload list
veyra publish --runtime browser-wasm --verbose`, { title: 'terminal', lang: 'bash' })}
<h2>VEY5444: native dependency is not browser compatible</h2>
<p>The project or one of its packages contains native files that cannot run in WebAssembly. The error names the package and the native asset path. Options:</p>
<ul>
  <li>Remove the native package for browser builds, for example <code>veyra remove Raylib-cs</code> in a browser-only copy of the project.</li>
  <li>Use JavaScript interop or a managed .NET library instead.</li>
  <li>Keep native packages for desktop targets; publish those with <code>--runtime win-x64</code>, <code>linux-x64</code>, <code>osx-arm64</code> and so on.</li>
</ul>
<p>Native header imports (<code>import "x.h" @link("x")</code>) also produce <code>VEY5444</code> for browser-wasm. The check is not specific to any package.</p>
<h2>veyra serve says browser output was not found</h2>
<p><code>VEY5452</code> means <code>publish/browser-wasm/index.html</code> does not exist. Publish first, or point <code>--output</code> at an existing published folder:</p>
${cb(`veyra publish --runtime browser-wasm
veyra serve --port 8080
# or serve another folder such as the built website
veyra serve --project . --output website/dist --port 8080`, { title: 'terminal', lang: 'bash' })}
<h2>Port already in use</h2>
<p><code>VEY5453: Cannot bind http://127.0.0.1:8080/</code> means another process holds the port. Choose another with <code>--port 8081</code>. VEY5453 is also used for a non-numeric or out-of-range port.</p>
<h2>Blank page or engine does not load</h2>
<ul>
  <li>Serve the output over HTTP with <code>veyra serve</code>; opening <code>index.html</code> from <code>file://</code> blocks module scripts and WebAssembly fetch.</li>
  <li>Make sure the server sends <code>application/wasm</code> for <code>.wasm</code> files; <code>veyra serve</code> does this automatically.</li>
  <li>Use a current browser with WebAssembly and ES modules; check the browser developer console for network or runtime errors.</li>
  <li>Publish with <code>--verbose</code> and confirm the output folder contains <code>_framework/</code>.</li>
</ul>
<h2>Playground timeouts or resource limits</h2>
<p>The Playground stops programs after 4,000,000 steps, 4 seconds of interpreted time, call depth 400, or a 6.5-second Worker timeout. An infinite loop or very large computation ends with a limit message instead of hanging the page. Click Run again after editing; Stop terminates the Worker immediately.</p>
<h2>Playground says a feature is not available</h2>
<p>The Playground blocks <code>std.io</code> filesystem functions, <code>std.json</code>, <code>std.browser</code>, <code>std.env</code>, legacy <code>readLine</code>, native imports, NuGet packages and .NET APIs outside the curated safe set. <code>std.io.input()</code> is supported interactively in the Playground. Use the CLI for the rest; see <a href="/docs/playground.html">Playground limits</a>.</p>
<h2>Package restore fails</h2>
<p><code>VEY5401</code>/<code>VEY5402</code> indicate network access issues, an unknown package/version, or a dependency conflict. Check the package ID and version, run <code>veyra restore --verbose</code> style diagnostics (run <code>veyra restore</code> and read the SDK-style output), and verify your NuGet source configuration in <code>[packages] sources</code>. <code>VEY5403</code> means the cache is incomplete: run <code>veyra restore</code> again.</p>
<h2>Zed extension is not in the registry</h2>
<p>That is expected for 1.2.1. The extension source is in <code>editors/zed</code> and can be loaded as a development extension in Zed. See <a href="/docs/editors.html">Editor integration</a>.</p>
<h2>JavaScript call fails in the browser</h2>
<ul>
  <li><code>JavaScript function 'x' was not found</code>: add <code>x</code> to the <code>functions</code> object in <code>app.js</code> and republish or edit the published <code>app.js</code>.</li>
  <li><b>Promise result error:</b> the function is async; use <code>std.browser.callAsync</code> with a one-argument callback function.</li>
  <li><b>Desktop interop error:</b> <code>std.browser</code> only works in a <code>browser-wasm</code> publish, not on desktop builds.</li>
  <li>Check the browser console for JavaScript exceptions; they are surfaced as Veyra errors with the function name.</li>
</ul>`,
  },
  {
    slug: 'migration',
    category: 'Guides',
    title: 'Migrate to 1.2.1',
    summary: 'Upgrade steps from Veyra 1.2.0 to 1.2.1, new language and standard library features, compatibility guarantees and known limitations.',
    html: `
<p>Veyra 1.2.1 is a backwards-compatible feature release. Existing 1.2.0 source code, manifests, packages and publish targets continue to build without changes. The 1.1.0 migration steps are in <a href="https://github.com/Sheldevv/Veyra/blob/main/docs/MIGRATION_1.1_TO_1.2.md">docs/MIGRATION_1.1_TO_1.2.md</a>.</p>
<h2>Upgrade steps</h2>
<ol>
  <li>Download the 1.2.1 CLI archive for your platform from the <a href="/downloads.html">Downloads page</a> and replace the previous CLI folder.</li>
  <li>Install the updated VS Code extension: <code>code --install-extension veyra-language-1.2.1.vsix</code>.</li>
  <li>Verify versions: <code>veyra --version</code> prints <code>veyra 1.2.1</code> and <code>veyra lsp --version</code> prints <code>Veyra Language Server 1.2.1</code>.</li>
  <li>Run <code>veyra restore</code> and <code>veyra build</code> to confirm existing projects still compile.</li>
  <li>Rebuild any website copy to pick up the updated Playground with interactive input.</li>
</ol>
<h2>What is new</h2>
<ul>
  <li><code>decimal</code> backed by <code>System.Decimal</code> (finite precision, about 28-29 digits) with literals, arithmetic, comparisons and conversions.</li>
  <li><code>number</code>, a tagged numeric type accepting integers, unsigned values, floats/doubles and decimals with documented promotion rules.</li>
  <li>Native ranged loops: <code>0..10</code>, <code>0...10</code>, <code>0..=10</code>, <code>0 until 10</code> and <code>range(start, end[, step])</code>.</li>
  <li><code>**</code> exponentiation, right-associative and tighter than <code>*</code>/<code>/</code>, preserving integer and decimal semantics where possible.</li>
  <li>Variadic functions and methods with <code>...values: T</code> and <code>params values: T[]</code>.</li>
  <li>Cross-platform <code>std.io.input()</code> with generic <code>input&lt;T&gt;</code>, type-token <code>input(msg, T)</code> and reliable contextual inference forms, including interactive browser Playground input.</li>
</ul>
<h2>Behavior changes to know</h2>
<ul>
  <li>New keywords/operators are additive. Existing identifiers named <code>until</code>, <code>params</code> and <code>number</code> remain usable where the grammar allows identifiers; avoid relying on them as type names.</li>
  <li><code>decimal</code> does not implicitly mix with <code>double</code>/<code>float</code>; add an explicit conversion. <code>number</code> with a float/double promotes to <code>double</code>.</li>
  <li>An untyped <code>input("...")</code> still returns <code>string</code> unless the assignment/return/call target reliably infers a supported primitive type. Use <code>input&lt;T&gt;</code> or <code>input(msg, T)</code> when inference is not available.</li>
  <li>Playground input replays execution from the start for each submitted line and is intended for console-only programs; external side effects before an input request would repeat. Desktop builds read stdin without replay.</li>
  <li><code>std.io</code> filesystem functions remain desktop-only; only <code>input()</code> is added to the browser Playground.</li>
  <li>A zero range step reports a compile-time error for constants (or a runtime error for variables). Integer ranges stop at limits rather than overflowing.</li>
  <li>The CLI, compiler, runtime, LSP, VS Code extension and Zed extension metadata all report version 1.2.1.</li>
</ul>
<h2>No changes required</h2>
<ul>
  <li>Veyra syntax, standard library calls and existing desktop/browser publish options are unchanged for existing programs.</li>
  <li>Existing manifests stay valid; new features need no manifest changes.</li>
  <li>NuGet dependencies, lock files and package cache layout are unchanged.</li>
  <li>Existing 1.2.0 builds and published applications continue to work.</li>
</ul>
<h2>Rollback</h2>
<p>Keep the previous CLI archive until you have verified your projects. To roll back, restore the 1.2.0 folder on <code>PATH</code> and the previous VSIX; source and manifest files need no downgrade edits.</p>`,
  },
];
