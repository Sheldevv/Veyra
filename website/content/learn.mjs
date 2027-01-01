export const learnSteps = [
  {
    title: 'Installation',
    html: `<p>Veyra ships as a small CLI that manages its own .NET SDK or uses an installed .NET 10 SDK. Download an archive for your platform from the <a href="/downloads.html">Downloads page</a> and put the extracted folder on your <code>PATH</code>.</p>
<p>Verify the install, then install or select the .NET SDK used for compiling generated C#:</p>`,
    code: `veyra --version
veyra dotnet install
veyra dotnet info`,
    file: 'terminal',
    output: `veyra 1.2.1`,
  },
  {
    title: 'Your first Veyra program',
    html: `<p>Create a project with <code>veyra new hello</code>. Veyra writes a <code>veyra.toml</code> manifest and a source folder. Every executable program starts at <code>fn main()</code> or at top-level statements.</p>`,
    code: `import std

fn main() {
    print("Hello, Veyra!")
}`,
    file: 'src/main.vey',
    output: `Hello, Veyra!`,
  },
  {
    title: 'Variables and types',
    html: `<p>Local variables are inferred with <code>name = value</code> or declared with an explicit type using <code>name: Type = value</code>. <code>const</code> declares a constant. Core types are <code>int</code>, <code>long</code>, <code>float</code>, <code>double</code>, <code>bool</code>, <code>char</code>, <code>string</code> and <code>dynamic</code>.</p>
<p>Variables must be assigned before they are read. Assignments and compound assignments like <code>+=</code> work as expected; braces control scope.</p>`,
    code: `import std

fn main() {
    count: int = 3
    ratio: float = 1.5
    language = "Veyra"
    const year = 2027
    count += 2
    print(language + " " + toString(year))
    print("count=" + toString(count) + " ratio=" + toString(ratio))
}`,
    file: 'src/main.vey',
    output: `Veyra 2027\ncount=5 ratio=1.5`,
  },
  {
    title: 'Functions',
    html: `<p>Functions use <code>fn</code>, typed parameters and an optional <code>-&gt; ReturnType</code>. A function without a return type returns <code>void</code>. Expression bodies are supported for short helpers, and parameters are passed by value (objects are references).</p>`,
    code: `import std

fn square(n: int) -> int {
    return n * n
}

fn describe(name: string, score: int) -> string {
    if score >= 90 {
        return name + " is excellent"
    }
    return name + " is improving"
}

fn main() {
    print(toString(square(7)))
    print(describe("Ada", 95))
}`,
    file: 'src/main.vey',
    output: `49\nAda is excellent`,
  },
  {
    title: 'Classes and structs',
    html: `<p>Classes declare fields and methods. Primary constructor parameters appear in parentheses and become fields automatically. Use <code>self.field</code> to access fields, <code>extends</code> to inherit, and <code>override</code> to replace a base method. <code>super</code> calls the base implementation.</p>
<p>Structs are lightweight named-field types compared by value. Enums declare named constants. <code>match</code> is an expression with literal, enum and wildcard patterns.</p>`,
    code: `import std

class Animal(name: string) {
    health = 100
    fn speak() -> string {
        return self.name + " makes a sound"
    }
}

class Dog(name: string) extends Animal(name) {
    override fn speak() -> string {
        return self.name + " says woof"
    }
}

struct Point {
    x: int
    y: int
}

fn main() {
    dog = Dog("Rex")
    print(dog.speak())
    p = Point(3, 4)
    print(toString(p.x + p.y))
    print(match 2 { 1 => "one", 2 => "two", _ => "many" })
}`,
    file: 'src/main.vey',
    output: `Rex says woof\n7\ntwo`,
  },
  {
    title: 'Collections',
    html: `<p>Veyra has lists (<code>T[]</code>), fixed arrays (<code>T[n]</code>), sets (<code>set[T]</code>) and dictionaries (<code>dict[T]</code>). Collection literals infer their types. Lists support <code>add</code>, <code>insert</code>, <code>remove</code>, <code>removeAt</code>, <code>contains</code>, <code>indexOf</code>, <code>clear</code>, plus <code>map</code>, <code>filter</code>, <code>forEach</code>, <code>any</code>, <code>all</code> and <code>reduce</code>.</p>`,
    code: `import std

fn main() {
    numbers = [1, 2, 3, 4]
    doubled = numbers.map((n) => n * 2)
    print(toString(doubled.filter((n) => n > 4)))
    print(toString(doubled.reduce(0, (a, b) => a + b)))

    scores = {"Ada": 98, "Linus": 91}
    scores["Grace"] = 100
    print("Grace=" + toString(scores["Grace"]))

    tags = {"veyra", "dotnet", "veyra"}
    print("tags=" + toString(tags.length))
}`,
    file: 'src/main.vey',
    output: `[6, 8]\n20\nGrace=100\ntags=2`,
  },
  {
    title: 'Control flow',
    html: `<p>Conditions use parentheses: <code>if (condition) { ... } else { ... }</code>. Loops include <code>while</code>, infinite <code>loop</code>, C-style <code>for</code>, and <code>for (item in collection)</code>. <code>break</code> and <code>continue</code> work in loops. <code>switch</code> supports enum/literal cases and <code>default</code>.</p>`,
    code: `import std

fn main() {
    total = 0
    for (n in [1, 2, 3, 4, 5]) {
        if n == 3 { continue }
        total += n
    }
    print("total=" + toString(total))

    count = 0
    while count < 3 {
        count++
    }
    print("count=" + toString(count))
}`,
    file: 'src/main.vey',
    output: `total=12\ncount=3`,
  },
  {
    title: 'Imports and namespaces',
    html: `<p><code>import</code> makes a namespace, standard module or local file available. <code>using</code> brings accessible members into unqualified scope; <code>as</code> creates an alias. Standard modules can be qualified (<code>std.text.trim</code>, <code>math.sqrt</code> after <code>import std.math</code>) or unqualified after <code>using</code>.</p>
<p>User declarations can live in namespaces. Use <code>import Namespace</code> and refer to types/functions through the namespace or with <code>using Namespace</code>.</p>`,
    code: `import std
import std.math
import std.text
import System
using System

fn main() {
    print(toString(math.sqrt(81.0)))
    print(std.text.trim("  hello  "))
    Console.WriteLine("max=" + toString(Math.Max(4, 9)))
}`,
    file: 'src/main.vey',
    output: `9\nhello\nmax=9`,
  },
  {
    title: 'Error handling',
    html: `<p>Errors use <code>throw</code> with an <code>Error</code> value: <code>throw new Error("message")</code>. Catch them with <code>try</code>, <code>catch (Error err)</code> and optional <code>finally</code>. Runtime operations such as invalid indexes, missing dictionary keys and failed file reads throw catchable Veyra errors. Use <code>panic(message)</code> from <code>import std</code> as a convenience.</p>`,
    code: `import std

fn risky(flag: bool) {
    if !flag {
        throw new Error("flag was false")
    }
}

fn main() {
    try {
        risky(false)
    } catch (Error err) {
        print("caught: " + err.message)
    } finally {
        print("finished")
    }
}`,
    file: 'src/main.vey',
    output: `caught: flag was false\nfinished`,
  },
  {
    title: '.NET interoperability',
    html: `<p>Veyra compiles to C# and can reference .NET types directly. Add a package with <code>veyra add</code>, <code>import System</code> or another namespace, and call static or instance methods. Constructor calls use <code>new Type(args)</code>. Overload resolution, enums, structs and properties come from real .NET metadata.</p>
<div class="callout"><strong>Playground note:</strong> the browser Playground includes metadata for common <code>System</code> types and supports the example below. The full desktop compiler can load any .NET package restored from NuGet.</div>`,
    code: `import std
import System
using System

fn main() {
    Console.WriteLine("Hello from .NET")
    print("max=" + toString(Math.Max(10, 42)))

    builder = new StringBuilder()
    builder.Append("Veyra ")
    builder.AppendLine("on .NET")
    Console.Write(builder.ToString())
}`,
    file: 'src/main.vey',
    output: `Hello from .NET\nmax=42\nVeyra on .NET`,
  },
  {
    title: 'Project configuration',
    html: `<p>A project is a directory with <code>veyra.toml</code>. The manifest declares the project name, version, target framework, language profile, build settings, assets, dependencies, publish settings and language version. <code>veyra new</code> writes a complete default manifest; <code>veyra init</code> adds one to an existing folder.</p>`,
    code: `[project]
name = "HelloApp"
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

[assets]
directories = ["assets"]
files = ["extra/credits.txt"]

[dependencies]
"Raylib-cs" = "8.1.0"`,
    file: 'veyra.toml',
  },
  {
    title: 'Building and publishing',
    html: `<p><code>veyra build</code> compiles to <code>build/&lt;configuration&gt;/&lt;name&gt;.dll</code>. <code>veyra run</code> builds and runs. <code>veyra publish</code> invokes the .NET SDK publish pipeline for a runtime identifier, with options for self-contained output, single-file packaging and Native AOT.</p>
<p><code>--runtime all</code> publishes the six desktop targets in one batch. Framework-dependent builds require a matching .NET runtime on the target machine; self-contained builds include it.</p>`,
    code: `# Build and run
veyra build
veyra publish --runtime linux-x64

# Self-contained single executable
veyra publish --runtime win-x64 --self-contained --single-file

# All six desktop targets
veyra publish --runtime all`,
    file: 'terminal',
    output: `Published HelloApp (linux-x64, self-contained) -> .../publish/linux-x64/HelloApp`,
  },
  {
    title: 'Browser WebAssembly development',
    html: `<p>Browser publishing is a real .NET WebAssembly publish. Veyra generates a browser entry point and host files, validates dependencies for browser compatibility, embeds project assets for the existing <code>Assets</code> API and copies published static files to <code>publish/browser-wasm/</code>.</p>
<p>Install the official workload once, then publish and serve locally. <code>veyra serve</code> listens on loopback only (default <code>http://127.0.0.1:8080/</code>). Use <code>std.browser</code> to call JavaScript functions registered in <code>app.js</code>, and call Veyra functions from JavaScript with <code>window.VeyraApp.call("name", ...args)</code>.</p>
<p>Synchronous calls use <code>call</code>/<code>callText</code>/<code>callBool</code>/<code>callNumber</code>/<code>callInt</code>. Asynchronous calls use <code>callAsync(name, argsJson, callback)</code>; the named Veyra callback receives <code>{"ok":true,"value":...}</code> or <code>{"ok":false,"error":"..."}</code>.</p>
<p>File-system APIs that need real files are not available in the browser. <code>Assets.readText</code> and <code>Assets.readBytes</code> read embedded assets and work in browser-wasm; <code>Assets.load</code> requires a writable file system and is desktop-only.</p>
<div class="callout"><strong>Playground note:</strong> the Playground blocks <code>std.browser</code> on purpose because user code cannot access the website's JavaScript context, so the snippet above reports that error there. The output shown below is what the program prints after a real <code>browser-wasm</code> publish. The pure-Veyra Browser-ready example in the Playground runs without interop.</div>
<p>Install the workload once, then publish and serve the output on loopback:</p>
<pre class="code"><code>dotnet workload install wasm-tools
veyra publish --runtime browser-wasm
veyra serve --port 8080</code></pre>
<p>See <a href="/docs/browser-wasm.html">Browser WebAssembly</a> and <a href="/docs/javascript-interop.html">JavaScript interop</a> for complete reference material.</p>`,
    code: `import std
import std.browser

fn main() {
    print("Hello from browser WebAssembly!")
    print(std.browser.callText("greet", "[\\"Veyra\\"]"))
}`,
    file: 'src/main.vey',
    output: `Hello from browser WebAssembly!\nHello, Veyra!`,
  },
];
