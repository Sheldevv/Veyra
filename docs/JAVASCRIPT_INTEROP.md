# JavaScript interop

Browser applications communicate through `std.browser` on the Veyra side and
`window.VeyraApp` on the JavaScript side. The bridge uses the official .NET WebAssembly
`[JSExport]` / `dotnet.js` infrastructure wired by the generated browser entry point.

`std.browser` is a pure-managed static class in `Veyra.Runtime` (`Veyra.Std.Browser`). Its
delegates are configured only by the generated browser host, so desktop projects acquire no
browser dependency. Calling an interop function on a desktop build throws a catchable
`VeyraError` that explains `browser-wasm` is required and shows the publish command.

## Defining JavaScript functions

Edit the `functions` object in the published `app.js`:

```js
const functions = {
  greet: (name) => `Hello, ${name ?? 'world'}!`,
  add: (a, b) => Number(a) + Number(b),
  platform: () => navigator.userAgent,
  echo: (...args) => args,
  fetchMessage: async () => await Promise.resolve("ready"),
};
```

Veyra calls functions by name with a JSON array of arguments. JavaScript functions can be
synchronous or return a Promise.

## Calling JavaScript from Veyra

| Veyra API | Returns | Use |
| --- | --- | --- |
| `std.browser.call(name)` | `string` | Call with no arguments; returns JSON text. |
| `std.browser.call(name, argsJson)` | `string` | Call with JSON array text; returns JSON text. |
| `std.browser.callText(name[, argsJson])` | `string` | Unquotes a JSON string result. |
| `std.browser.callBool(name, argsJson)` | `bool` | Converts the result to bool. |
| `std.browser.callNumber(name, argsJson)` | `double` | Converts the result to a number. |
| `std.browser.callInt(name, argsJson)` | `int` | Converts the result to a 32-bit integer. |
| `std.browser.callAsync(name, argsJson, callback)` | `void` | Starts an async call and invokes the named Veyra callback with the JSON outcome. |

```veyra
import std
import std.text
import std.browser

fn main() {
    print(std.browser.callText("greet", "[\"Veyra\"]"))
    print("2 + 3 = " + toString(std.browser.callInt("add", "[2, 3]")))
    platform = std.browser.callText("platform")
    print("platform starts: " + std.text.substring(platform, 0, 1))
}
```

`call` returns JSON text such as `"\"hello\""`, `true`, `2.5` or `[1,2]`. The typed helpers
convert that JSON to Veyra values and raise a catchable `Error` if the result has the wrong
shape. Missing functions raise a catchable `Error` naming the missing function.

## Asynchronous calls

Calling an async JavaScript function with a synchronous helper reports an error that tells you
to use `callAsync`. `callAsync` returns immediately and schedules the callback on the .NET
runtime. The callback must be a top-level or static function with one `string` parameter. It
receives a JSON object:

- Success: `{"ok":true,"value":<result>}`
- Failure: `{"ok":false,"error":"message"}`

```veyra
import std
import std.browser

fn onMessage(resultJson: string) {
    print("async result: " + resultJson)
}

fn main() {
    print("starting async call")
    std.browser.callAsync("fetchMessage", "[]", "onMessage")
}
```

The page keeps running while the promise settles. Callback output goes to the page console and
the browser developer console.

## Calling Veyra from JavaScript

Top-level functions with supported primitive or string parameter/return types are exported
automatically. Call them after startup:

```js
const result = await window.VeyraApp.call("add", 10, 32);
console.log(result); // 42
```

Supported parameter and return types: `int`, `long`, `double`, `float`, `bool`, `string`,
`dynamic`, `char`, plus `void` returns. Unsupported signatures are skipped and reported by the
publish command. `main` is the program entry point and is not a JS-callable export.

The generated export dispatcher is `VeyraBrowserExports.dispatch`, compiled with `[JSExport]`.
`window.VeyraApp.call` validates the function name and maps errors to rejected promises.

## Error handling

- Missing JavaScript functions, JavaScript exceptions and rejected promises become catchable
  Veyra `Error` values for synchronous calls (`catch (Error err)`).
- Async failures arrive as `{"ok":false,"error":"..."}`.
- Desktop use throws a catchable error explaining that `browser-wasm` is required.
- A Promise returned to a synchronous helper reports an error telling you to use `callAsync`.

## Limits

- Arguments and return values cross as JSON. Functions and DOM nodes cannot be passed; use
  strings, numbers, booleans, arrays, objects and null.
- Synchronous calls block the browser main thread while JavaScript runs; keep them short. Use
  `callAsync` for network, timers and other waiting work.
- Do not perform blocking .NET waits on the browser main thread.
- The Playground blocks `std.browser` because it does not expose the website's JavaScript
  context to user code.
