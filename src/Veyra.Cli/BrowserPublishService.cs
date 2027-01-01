using System.Diagnostics;
using System.Security;
using System.Text;
using System.Text.Json;
using Veyra.CodeGen;
using Veyra.Core.Configuration;
using Veyra.Core.Diagnostics;
using Veyra.Core.Types;
using Veyra.IR;

namespace Veyra.Cli;

/// <summary>Publishes a Veyra application as a real .NET browser-wasm application.</summary>
public static class BrowserPublishService
{
    public const string RuntimeIdentifier = "browser-wasm";
    public const string DefaultOutputRelative = "publish/browser-wasm";

    public static bool IsBrowserWasm(string? runtime) =>
        string.Equals(runtime, RuntimeIdentifier, StringComparison.OrdinalIgnoreCase);

    /// <summary>Validates dependencies and language features that cannot run in browser-wasm.</summary>
    public static void Validate(PipelineResult result, string projectDirectory, DiagnosticBag diagnostics)
    {
        if (result.Model is { NativeImports.Count: > 0 })
        {
            diagnostics.Error("VEY5444",
                "Native C header imports are not supported for browser-wasm publishing. Use managed .NET packages or the std.browser JavaScript interop API.",
                Veyra.Core.SourceSpan.Synthetic());
        }

        var lockFile = PackageManager.LoadLock(projectDirectory);
        if (lockFile is null) return;
        foreach (var pair in lockFile.Packages.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
        {
            var packageDirectory = Path.Combine(projectDirectory, PackageManager.PackagesDirectoryName, pair.Key.ToLowerInvariant(), pair.Value.Version);
            if (!Directory.Exists(packageDirectory)) continue;
            var runtimes = Path.Combine(packageDirectory, "runtimes");
            if (!Directory.Exists(runtimes)) continue;
            var browserDir = Path.Combine(runtimes, RuntimeIdentifier, "native");
            var browserFiles = Directory.Exists(browserDir)
                ? Directory.EnumerateFiles(browserDir, "*", SearchOption.AllDirectories).OrderBy(f => f, StringComparer.Ordinal).ToList()
                : new List<string>();
            if (browserFiles.Count > 0)
            {
                var names = string.Join(", ", browserFiles.Select(f => Path.GetRelativePath(packageDirectory, f).Replace('\\', '/')));
                diagnostics.Error("VEY5444",
                    $"Package '{pair.Key}' {pair.Value} contains native browser-wasm asset(s): {names}. Veyra 1.2.1 browser-wasm publishing does not link package native archives or native libraries. Use a managed browser-compatible package or call JavaScript through std.browser.",
                    Veyra.Core.SourceSpan.Synthetic());
                continue;
            }
            var otherNative = Directory.EnumerateDirectories(runtimes)
                .Where(d => !string.Equals(Path.GetFileName(d), RuntimeIdentifier, StringComparison.OrdinalIgnoreCase))
                .Select(d => Path.Combine(d, "native"))
                .Where(Directory.Exists)
                .SelectMany(d => Directory.EnumerateFiles(d, "*", SearchOption.AllDirectories))
                .Select(f => Path.GetRelativePath(packageDirectory, f).Replace('\\', '/'))
                .OrderBy(f => f, StringComparer.Ordinal)
                .ToList();
            if (otherNative.Count > 0)
            {
                diagnostics.Error("VEY5444",
                    $"Package '{pair.Key}' {pair.Value} has native runtime assets only for other platforms ({string.Join(", ", otherNative)}). It is not compatible with browser-wasm unless the package supplies managed-only code. Use a browser-compatible package or JavaScript interop through std.browser.",
                    Veyra.Core.SourceSpan.Synthetic());
            }
        }
    }

    public static bool Publish(PipelineResult result, VeyraManifest manifest, string projectDirectory, string stagingDirectory, string outputDirectory, TextWriter output, TextWriter error, out string failureCode)
    {
        failureCode = "VEY5441";
        if (string.IsNullOrWhiteSpace(stagingDirectory) || string.IsNullOrWhiteSpace(outputDirectory))
        {
            error.WriteLine("error VEY5441: Missing staging or output directory.");
            return false;
        }
        Directory.CreateDirectory(stagingDirectory);
        var stagedOutput = Path.Combine(stagingDirectory, "out");
        if (Directory.Exists(stagedOutput)) Directory.Delete(stagedOutput, recursive: true);
        var wwwroot = Path.Combine(stagingDirectory, "wwwroot");
        if (Directory.Exists(wwwroot)) Directory.Delete(wwwroot, recursive: true);
        Directory.CreateDirectory(wwwroot);

        var assemblyName = result.AssemblyName;
        File.WriteAllText(Path.Combine(stagingDirectory, "Program.cs"), result.GeneratedSource ?? "");
        File.WriteAllText(Path.Combine(stagingDirectory, "BrowserSupport.cs"), BuildBrowserSupport());
        File.WriteAllText(Path.Combine(stagingDirectory, "BrowserExports.cs"), BuildBrowserExports(result.Module));
        foreach (var asset in result.Assets)
        {
            if (!File.Exists(asset.SourcePath)) continue;
            var destination = Path.Combine(wwwroot, "assets", WebAssetRelativePath(asset.Key));
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(asset.SourcePath, destination, overwrite: true);
        }
        File.WriteAllText(Path.Combine(wwwroot, "index.html"), BuildIndexHtml(manifest, assemblyName, result.Assets.Count > 0));
        File.WriteAllText(Path.Combine(wwwroot, "app.js"), BuildAppJs(assemblyName));
        File.WriteAllText(Path.Combine(wwwroot, "app.css"), BuildAppCss(manifest.ProjectName));
        var projectFile = Path.Combine(stagingDirectory, assemblyName + ".csproj");
        File.WriteAllText(projectFile, BuildProjectXml(result, manifest));

        var host = DotNetManager.ResolveDotNetHost(stagingDirectory);
        var startInfo = new ProcessStartInfo(host)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = stagingDirectory,
        };
        startInfo.ArgumentList.Add("publish");
        startInfo.ArgumentList.Add(projectFile);
        startInfo.ArgumentList.Add("-c");
        startInfo.ArgumentList.Add("Release");
        startInfo.ArgumentList.Add("-o");
        startInfo.ArgumentList.Add(stagedOutput);
        startInfo.ArgumentList.Add("--nologo");
        startInfo.ArgumentList.Add("-v");
        startInfo.ArgumentList.Add("quiet");
        try
        {
            using var process = Process.Start(startInfo);
            if (process is null)
            {
                error.WriteLine($"error VEY5441: Cannot start '{host}'.");
                return false;
            }
            var stdout = process.StandardOutput.ReadToEnd();
            var stderr = process.StandardError.ReadToEnd();
            process.WaitForExit();
            if (process.ExitCode != 0)
            {
                error.WriteLine($"error VEY5441: dotnet publish for browser-wasm failed (exit code {process.ExitCode}).");
                if (!string.IsNullOrWhiteSpace(stderr)) error.WriteLine(stderr.Trim());
                if (!string.IsNullOrWhiteSpace(stdout)) error.WriteLine(stdout.Trim());
                if ((stderr + stdout).Contains("workload", StringComparison.OrdinalIgnoreCase))
                    error.WriteLine("Install the official .NET WebAssembly workload with 'dotnet workload install wasm-tools' and retry.");
                else
                    error.WriteLine("The browser-wasm target needs the .NET 10 SDK with the wasm-tools workload: dotnet workload install wasm-tools");
                return false;
            }
        }
        catch (Exception ex)
        {
            error.WriteLine($"error VEY5441: Cannot run dotnet publish for browser-wasm with '{host}': {ex.Message}");
            if (ex is System.ComponentModel.Win32Exception or FileNotFoundException)
                error.WriteLine("The .NET SDK was not found. Install .NET SDK 10.0, set DOTNET_ROOT, or run 'veyra dotnet install'.");
            return false;
        }

        var publishedRoot = Path.Combine(stagedOutput, "wwwroot");
        if (!File.Exists(Path.Combine(publishedRoot, "index.html")) || !Directory.Exists(Path.Combine(publishedRoot, "_framework")))
        {
            error.WriteLine($"error VEY5441: dotnet publish did not produce a browser-wasm wwwroot output in '{publishedRoot}'.");
            return false;
        }
        // Ensure custom files and assets are present even if the SDK layout changes.
        foreach (var source in new[] { "index.html", "app.js", "app.css" })
        {
            var destination = Path.Combine(publishedRoot, source);
            if (!File.Exists(destination)) File.Copy(Path.Combine(wwwroot, source), destination, overwrite: true);
        }
        foreach (var asset in result.Assets)
        {
            var destination = Path.Combine(publishedRoot, "assets", WebAssetRelativePath(asset.Key));
            if (!File.Exists(destination))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                File.Copy(asset.SourcePath, destination, overwrite: true);
            }
        }
        if (result.Assets.Count > 0) Directory.CreateDirectory(Path.Combine(wwwroot, "assets"));

        try
        {
            if (Directory.Exists(outputDirectory)) Directory.Delete(outputDirectory, recursive: true);
            Directory.CreateDirectory(outputDirectory);
            foreach (var source in Directory.EnumerateFiles(publishedRoot, "*", SearchOption.AllDirectories))
            {
                var relative = Path.GetRelativePath(publishedRoot, source);
                var destination = Path.Combine(outputDirectory, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                File.Copy(source, destination, overwrite: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            error.WriteLine($"error VEY5441: Cannot write browser-wasm output to '{outputDirectory}': {ex.Message}");
            return false;
        }
        finally
        {
            try { if (Directory.Exists(stagedOutput)) Directory.Delete(stagedOutput, recursive: true); } catch { /* best effort */ }
        }
        var index = Path.Combine(outputDirectory, "index.html");
        output.WriteLine($"Published {assemblyName} (browser-wasm, browser WebAssembly) -> {index}");
        return true;
    }

    private static string WebAssetRelativePath(string key)
    {
        var normalized = key.Replace('\\', '/').TrimStart('/');
        if (normalized.StartsWith("assets/", StringComparison.Ordinal)) normalized = normalized["assets/".Length..];
        return normalized.Replace('/', Path.DirectorySeparatorChar);
    }

    private static string BuildProjectXml(PipelineResult result, VeyraManifest manifest)
    {
        var references = new StringBuilder();
        var runtimeAssembly = CompilerPipeline.RuntimeAssemblyPath;
        references.AppendLine($"    <Reference Include=\"Veyra.Runtime\"><HintPath>{SecurityElement.Escape(runtimeAssembly)}</HintPath><Private>true</Private></Reference>");
        foreach (var reference in result.References)
        {
            if (!File.Exists(reference)) continue;
            var name = Path.GetFileNameWithoutExtension(reference);
            references.AppendLine($"    <Reference Include=\"{SecurityElement.Escape(name)}\"><HintPath>{SecurityElement.Escape(reference)}</HintPath><Private>true</Private></Reference>");
        }
        foreach (var asset in result.Assets)
        {
            if (!File.Exists(asset.SourcePath)) continue;
            var resourceName = "veyra.assets/" + asset.Key.Replace('\\', '/');
            references.AppendLine($"    <EmbeddedResource Include=\"{SecurityElement.Escape(asset.SourcePath)}\" LogicalName=\"{SecurityElement.Escape(resourceName)}\" />");
        }
        var sb = new StringBuilder();
        sb.AppendLine("<Project Sdk=\"Microsoft.NET.Sdk.BlazorWebAssembly\">");
        sb.AppendLine("  <PropertyGroup>");
        sb.AppendLine("    <OutputType>Exe</OutputType>");
        sb.AppendLine($"    <TargetFramework>{SecurityElement.Escape(manifest.TargetFramework)}</TargetFramework>");
        sb.AppendLine($"    <AssemblyName>{SecurityElement.Escape(result.AssemblyName)}</AssemblyName>");
        sb.AppendLine("    <RootNamespace>VeyraApp</RootNamespace>");
        sb.AppendLine("    <Nullable>disable</Nullable>");
        sb.AppendLine("    <ImplicitUsings>disable</ImplicitUsings>");
        sb.AppendLine("    <LangVersion>latest</LangVersion>");
        sb.AppendLine("    <EnableDefaultCompileItems>false</EnableDefaultCompileItems>");
        sb.AppendLine("    <AllowUnsafeBlocks>true</AllowUnsafeBlocks>");
        sb.AppendLine("    <InvariantGlobalization>true</InvariantGlobalization>");
        sb.AppendLine("    <BlazorEnableCompression>false</BlazorEnableCompression>");
        sb.AppendLine("    <DebugType>none</DebugType>");
        sb.AppendLine("    <DebugSymbols>false</DebugSymbols>");
        sb.AppendLine("    <UseAppHost>false</UseAppHost>");
        sb.AppendLine("    <NoWarn>CS0168;CS0219;CS0414;CS0649;CS1998;CS8600;CS8601;CS8602;CS8603;CS8604;CS8618;CS8625;CS0162</NoWarn>");
        sb.AppendLine("  </PropertyGroup>");
        sb.AppendLine("  <ItemGroup>");
        sb.AppendLine("    <Compile Include=\"Program.cs\" />");
        sb.AppendLine("    <Compile Include=\"BrowserSupport.cs\" />");
        sb.AppendLine("    <Compile Include=\"BrowserExports.cs\" />");
        sb.Append(references);
        sb.AppendLine("  </ItemGroup>");
        sb.AppendLine("</Project>");
        return sb.ToString();
    }

    private static string BuildBrowserSupport() => """
        // <auto-generated />
        #nullable disable
        #pragma warning disable CS1998
        using System;
        using System.IO;
        using System.Runtime.CompilerServices;
        using System.Runtime.InteropServices.JavaScript;
        using System.Text;

        namespace VeyraApp;

        internal static partial class BrowserSupport
        {
            [JSImport("globalThis.VeyraBridge.write")]
            internal static partial void JsWrite(string text);

            [JSImport("globalThis.VeyraBridge.invokeString")]
            internal static partial string InvokeString(string name, string argsJson);

            [JSImport("globalThis.VeyraBridge.invokeBool")]
            internal static partial bool InvokeBool(string name, string argsJson);

            [JSImport("globalThis.VeyraBridge.invokeNumber")]
            internal static partial double InvokeNumber(string name, string argsJson);

            [JSImport("globalThis.VeyraBridge.invokeInt")]
            internal static partial int InvokeInt(string name, string argsJson);

            [JSImport("globalThis.VeyraBridge.invokeAsync")]
            internal static partial void InvokeAsync(string name, string argsJson, string callback);

            [ModuleInitializer]
            internal static void Initialize()
            {
                Console.SetOut(new BrowserConsoleWriter());
                Console.SetError(new BrowserConsoleWriter());
                global::Veyra.Std.Browser.Configure(InvokeString, InvokeBool, InvokeNumber, InvokeInt, InvokeAsync);
            }

            private sealed class BrowserConsoleWriter : TextWriter
            {
                private readonly StringBuilder _buffer = new();
                public override Encoding Encoding => Encoding.UTF8;
                public override void Write(char value)
                {
                    _buffer.Append(value);
                    if (value == '\n') FlushBuffer();
                }
                public override void Write(string value)
                {
                    if (value is null) return;
                    _buffer.Append(value);
                    if (value.IndexOf('\n') >= 0) FlushBuffer();
                }
                public override void WriteLine(string value)
                {
                    _buffer.Append(value ?? "");
                    _buffer.Append('\n');
                    FlushBuffer();
                }
                private void FlushBuffer()
                {
                    if (_buffer.Length == 0) return;
                    var text = _buffer.ToString();
                    _buffer.Clear();
                    try { JsWrite(text); } catch { /* output bridge is unavailable during early startup */ }
                }
                public override void Flush() => FlushBuffer();
            }
        }
        """;

    private static string BuildBrowserExports(IrModule? module)
    {
        var sb = new StringBuilder();
        sb.AppendLine("// <auto-generated />");
        sb.AppendLine("#nullable disable");
        sb.AppendLine("using System;");
        sb.AppendLine("using System.Text.Json;");
        sb.AppendLine("using System.Runtime.InteropServices.JavaScript;");
        sb.AppendLine();
        sb.AppendLine("public partial class VeyraBrowserExports");
        sb.AppendLine("{");
        sb.AppendLine("    [JSExport]");
        sb.AppendLine("    public static string dispatch(string function, string argsJson)");
        sb.AppendLine("    {");
        sb.AppendLine("        try");
        sb.AppendLine("        {");
        sb.AppendLine("            using var document = JsonDocument.Parse(string.IsNullOrWhiteSpace(argsJson) ? \"[]\" : argsJson);");
        sb.AppendLine("            var args = document.RootElement;");
        sb.AppendLine("            if (args.ValueKind != JsonValueKind.Array) throw new ArgumentException(\"Arguments must be a JSON array.\");");
        sb.AppendLine("            switch (function)");
        sb.AppendLine("            {");
        var exported = new List<IrFunction>();
        if (module is not null)
        {
            foreach (var function in module.Functions)
            {
                if (function.IsMethod || function.Body is null && function.ExpressionBody is null) continue;
                if (!IsExportable(function)) continue;
                if (exported.Any(f => f.Name == function.Name && f.Parameters.Count == function.Parameters.Count &&
                                      f.Parameters.Select(p => p.Type.DisplayName).SequenceEqual(function.Parameters.Select(p => p.Type.DisplayName)))) continue;
                exported.Add(function);
                var csName = CSharpNaming.Sanitize(function.Name);
                var args = string.Join(", ", function.Parameters.Select((p, i) => ArgExpression(p.Type, i)));
                var call = $"__VeyraProgram.{csName}({args})";
                var result = function.ReturnType.Kind == TypeKind.Void ? $"{call}; return \"null\";" : $"return JsonSerializer.Serialize({call});";
                sb.AppendLine($"                case \"{Escape(function.Name)}\": {result}");
            }
        }
        sb.AppendLine("                default: return JsonSerializer.Serialize(new { __veyraError = \"No exported Veyra function named '\" + function + \"'.\" });");
        sb.AppendLine("            }");
        sb.AppendLine("        }");
        sb.AppendLine("        catch (Exception error)");
        sb.AppendLine("        {");
        sb.AppendLine("            return JsonSerializer.Serialize(new { __veyraError = error.Message });");
        sb.AppendLine("        }");
        sb.AppendLine("    }");
        sb.AppendLine("    private static string GetString(JsonElement args, int index) => args[index].ValueKind == JsonValueKind.String ? args[index].GetString() ?? string.Empty : args[index].GetRawText();");
        sb.AppendLine("    private static char GetChar(JsonElement args, int index) { var s = GetString(args, index); return s.Length > 0 ? s[0] : '\\0'; }");
        sb.AppendLine("}");
        return sb.ToString();

        static bool IsExportable(IrFunction function)
        {
            if (!IsSupported(function.ReturnType)) return false;
            return function.Parameters.All(p => IsSupported(p.Type));
        }
        static bool IsSupported(VeyraType type) =>
            type.Kind is TypeKind.Int or TypeKind.UInt or TypeKind.Byte or TypeKind.SByte or TypeKind.Short or TypeKind.UShort
                or TypeKind.Long or TypeKind.ULong or TypeKind.Float or TypeKind.Double or TypeKind.Bool or TypeKind.Char
                or TypeKind.String or TypeKind.Void or TypeKind.Dynamic;
        static string ArgExpression(VeyraType type, int index) => type.Kind switch
        {
            TypeKind.String => $"GetString(args, {index})",
            TypeKind.Bool => $"args[{index}].GetBoolean()",
            TypeKind.Int => $"args[{index}].GetInt32()",
            TypeKind.UInt => $"args[{index}].GetUInt32()",
            TypeKind.Byte => $"args[{index}].GetByte()",
            TypeKind.SByte => $"args[{index}].GetSByte()",
            TypeKind.Short => $"args[{index}].GetInt16()",
            TypeKind.UShort => $"args[{index}].GetUInt16()",
            TypeKind.Long => $"args[{index}].GetInt64()",
            TypeKind.ULong => $"args[{index}].GetUInt64()",
            TypeKind.Float => $"(float)args[{index}].GetDouble()",
            TypeKind.Double => $"args[{index}].GetDouble()",
            TypeKind.Char => $"GetChar(args, {index})",
            _ => $"(dynamic)args[{index}].Clone()",
        };
    }

    private static string Escape(string value) => value.Replace("\\", "\\\\").Replace("\"", "\\\"");

    private static string BuildIndexHtml(VeyraManifest manifest, string assemblyName, bool hasAssets)
    {
        var title = SecurityElement.Escape(string.IsNullOrWhiteSpace(manifest.ProjectName) ? assemblyName : manifest.ProjectName);
        var version = SecurityElement.Escape(manifest.Version);
        return $$"""
            <!DOCTYPE html>
            <html lang="en">
            <head>
              <meta charset="utf-8">
              <meta name="viewport" content="width=device-width, initial-scale=1">
              <title>{{title}}</title>
              <link rel="stylesheet" href="app.css">
            </head>
            <body>
              <main class="shell">
                <header class="bar">
                  <div class="brand"><span class="mark">V</span><span>{{title}}</span></div>
                  <span class="pill">Veyra {{version}} · WebAssembly</span>
                </header>
                <section class="panel">
                  <div class="panel-head"><span>Output</span><span id="veyra-status">Starting .NET runtime…</span></div>
                  <pre id="veyra-output" aria-live="polite"></pre>
                </section>
                {{(hasAssets ? "<p class=\"hint\">Project assets are served from <code>assets/</code>.</p>" : "")}}
              </main>
              <script type="module" src="app.js"></script>
            </body>
            </html>
            """;
    }

    private static string BuildAppJs(string assemblyName) => $$"""
        // Veyra browser-wasm host. Edit this file to add JavaScript functions for
        // std.browser / Veyra.Std.Browser calls. Async functions can be called with
        // Browser.callAsync(name, argsJson, "veyraCallback").
        import { dotnet } from './_framework/dotnet.js';

        const output = document.getElementById('veyra-output');
        const status = document.getElementById('veyra-status');
        const functions = {
          greet: (name) => `Hello, ${name ?? 'world'}!`,
          add: (a, b) => Number(a) + Number(b),
          platform: () => navigator.userAgent,
          echo: (...args) => args,
        };
        function write(text) {
          if (output) output.textContent += text;
          console.log(text.replace(/\n$/, ''));
        }
        function parseArgs(argsJson) {
          const value = JSON.parse(argsJson || '[]');
          if (!Array.isArray(value)) throw new Error('JavaScript arguments must be a JSON array.');
          return value;
        }
        function lookup(name) {
          const fn = functions[name] || globalThis.VeyraFunctions?.[name];
          if (typeof fn !== 'function') throw new Error(`JavaScript function '${name}' is not registered in app.js.`);
          return fn;
        }
        function syncResult(name, argsJson) {
          const result = lookup(name)(...parseArgs(argsJson));
          if (result && typeof result.then === 'function') {
            throw new Error(`JavaScript function '${name}' returned a Promise. Use Browser.callAsync instead.`);
          }
          return result;
        }
        window.VeyraBridge = {
          write,
          register(name, fn) { functions[name] = fn; },
          invokeString(name, argsJson) { return JSON.stringify(syncResult(name, argsJson) ?? null); },
          invokeBool(name, argsJson) { return Boolean(syncResult(name, argsJson)); },
          invokeNumber(name, argsJson) { return Number(syncResult(name, argsJson)); },
          invokeInt(name, argsJson) { return Math.trunc(Number(syncResult(name, argsJson))); },
          invokeAsync(name, argsJson, callback) {
            let promise;
            try {
              promise = Promise.resolve(lookup(name)(...parseArgs(argsJson)));
            } catch (error) {
              promise = Promise.reject(error);
            }
            promise.then(
              (value) => invokeCallback(callback, { ok: true, value: value ?? null }),
              (error) => invokeCallback(callback, { ok: false, error: String(error?.message ?? error) })
            );
          },
          _dotnetCall: null,
        };
        function invokeCallback(callback, payload) {
          try {
            if (typeof window.VeyraBridge._dotnetCall !== 'function') return;
            const raw = window.VeyraBridge._dotnetCall(callback, JSON.stringify([JSON.stringify(payload)]));
            const parsed = JSON.parse(raw);
            if (parsed && parsed.__veyraError) console.error('Veyra callback failed:', parsed.__veyraError);
          } catch (error) {
            console.error('Veyra callback failed:', error);
          }
        }
        const runtime = await dotnet.create();
        const config = runtime.getConfig();
        const exports = await runtime.getAssemblyExports(config.mainAssemblyName);
        window.VeyraBridge._dotnetCall = (name, argsJson) => exports.VeyraBrowserExports.dispatch(name, argsJson);
        window.VeyraApp = {
          async call(name, ...args) {
            const raw = await exports.VeyraBrowserExports.dispatch(name, JSON.stringify(args));
            const parsed = JSON.parse(raw);
            if (parsed && parsed.__veyraError) throw new Error(parsed.__veyraError);
            return parsed;
          },
        };
        if (status) status.textContent = 'Running';
        try {
          await runtime.runMain(config.mainAssemblyName, []);
          if (status) status.textContent = 'Finished';
        } catch (error) {
          if (status) status.textContent = 'Stopped with an error';
          write(`\n[unhandled error] ${error?.message ?? error}\n`);
          console.error(error);
        }
        """;

    private static string BuildAppCss(string projectName) => """
        :root { color-scheme: dark; --bg: #0b0f14; --panel: #111821; --line: #223041; --text: #e6edf5; --muted: #8fa3b8; --accent: #6aa7ff; }
        * { box-sizing: border-box; }
        body { margin: 0; background: radial-gradient(circle at 15% 0%, #172236 0, var(--bg) 42%); color: var(--text); font: 15px/1.55 ui-sans-serif, system-ui, -apple-system, "Segoe UI", sans-serif; }
        .shell { width: min(920px, calc(100% - 32px)); margin: 0 auto; padding: 28px 0 40px; }
        .bar { display: flex; align-items: center; justify-content: space-between; gap: 12px; flex-wrap: wrap; margin-bottom: 18px; }
        .brand { display: flex; align-items: center; gap: 10px; font-weight: 700; letter-spacing: -0.01em; }
        .mark { display: grid; place-items: center; width: 30px; height: 30px; border-radius: 8px; background: var(--accent); color: #07101c; font-weight: 800; }
        .pill { border: 1px solid var(--line); border-radius: 999px; padding: 4px 10px; color: var(--muted); font-size: 12px; }
        .panel { border: 1px solid var(--line); border-radius: 12px; overflow: hidden; background: var(--panel); box-shadow: 0 18px 50px rgba(0,0,0,.28); }
        .panel-head { display: flex; justify-content: space-between; gap: 12px; padding: 10px 14px; border-bottom: 1px solid var(--line); color: var(--muted); font-size: 12px; text-transform: uppercase; letter-spacing: .08em; }
        #veyra-output { margin: 0; min-height: 220px; max-height: 65vh; overflow: auto; padding: 16px; font: 13px/1.55 ui-monospace, SFMono-Regular, Menlo, Consolas, monospace; white-space: pre-wrap; word-break: break-word; }
        .hint { color: var(--muted); font-size: 12px; }
        code { color: var(--accent); }
        """;
}
