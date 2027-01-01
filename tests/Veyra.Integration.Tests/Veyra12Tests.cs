using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Veyra.Cli;
using Veyra.Core.Diagnostics;
using Xunit;

namespace Veyra.Integration.Tests;

/// <summary>Regression tests for Veyra 1.2: browser-wasm publishing, veyra serve, interop runtime and package search.</summary>
public class Veyra12Tests
{
    private sealed record CliOutcome(int ExitCode, string Out, string Err);

    private static CliOutcome Cli(params string[] args)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var exitCode = Veyra.Cli.Program.Run(args, stdout, stderr);
        return new CliOutcome(exitCode, stdout.ToString().Replace("\r\n", "\n"), stderr.ToString().Replace("\r\n", "\n"));
    }

    private static string NewTempDirectory(string prefix)
    {
        var directory = Path.Combine(Path.GetTempPath(), prefix + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }

    private static void WriteProject(string project, string source, string extraToml = "", IReadOnlyDictionary<string, string>? files = null)
    {
        Directory.CreateDirectory(Path.Combine(project, "src"));
        File.WriteAllText(Path.Combine(project, "src", "main.vey"), source);
        File.WriteAllText(Path.Combine(project, "veyra.toml"),
            "[project]\nname = \"Demo\"\nversion = \"0.1.0\"\nentry = \"src/main.vey\"\n\n" +
            "[build]\ntarget = \"executable\"\nconfiguration = \"Debug\"\nsources = [\"src\"]\n\n" +
            "[dotnet]\ntarget_framework = \"net10.0\"\n\n" + extraToml);
        if (files is null) return;
        foreach (var pair in files)
        {
            var path = Path.Combine(project, pair.Key);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, pair.Value);
        }
    }

    private static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    [Fact]
    public void ServeReportsMissingBrowserOutputAndInvalidPort()
    {
        var root = NewTempDirectory("veyra-serve-");
        try
        {
            WriteProject(root, "import std\n\nfn main() { print(\"hi\") }\n");
            var missing = Cli("serve", "--project", root, "--output", Path.Combine(root, "does-not-exist"), "--port", FreePort().ToString());
            Assert.Equal(1, missing.ExitCode);
            Assert.Contains("VEY5452", missing.Err);
            Assert.Contains("veyra publish --runtime browser-wasm", missing.Err);

            var badPort = Cli("serve", "--project", root, "--port", "not-a-port");
            Assert.Equal(2, badPort.ExitCode);
            Assert.Contains("VEY5453", badPort.Err);
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { /* best effort */ }
        }
    }

    [Fact]
    public async Task StaticFileServerServesMimeTypesAndRejectsTraversal()
    {
        var parent = NewTempDirectory("veyra-static-");
        var root = Path.Combine(parent, "site");
        Directory.CreateDirectory(Path.Combine(root, "_framework"));
        Directory.CreateDirectory(Path.Combine(root, "assets"));
        File.WriteAllText(Path.Combine(parent, "secret.txt"), "do not serve");
        File.WriteAllText(Path.Combine(root, "index.html"), "<!doctype html><title>Veyra</title>");
        File.WriteAllText(Path.Combine(root, "app.js"), "export const ok = true;");
        File.WriteAllBytes(Path.Combine(root, "_framework", "app.wasm"), new byte[] { 0, 97, 115, 109 });
        File.WriteAllText(Path.Combine(root, "assets", "note.txt"), "asset body");
        var port = FreePort();
        using var server = new StaticFileServer(root, port);
        server.Start();
        try
        {
            Assert.StartsWith("http://127.0.0.1:", server.Url);
            Assert.EndsWith($":{port}/", server.Url);
            using var client = new HttpClient { BaseAddress = new Uri(server.Url) };
            var index = await client.GetAsync("/");
            Assert.Equal(HttpStatusCode.OK, index.StatusCode);
            Assert.Contains("text/html", index.Content.Headers.ContentType!.ToString());
            Assert.Contains("Veyra", await index.Content.ReadAsStringAsync());

            var wasm = await client.GetAsync("/_framework/app.wasm");
            Assert.Equal(HttpStatusCode.OK, wasm.StatusCode);
            Assert.Equal("application/wasm", wasm.Content.Headers.ContentType!.MediaType);

            var js = await client.GetAsync("/app.js");
            Assert.Equal("text/javascript", js.Content.Headers.ContentType!.MediaType);

            var asset = await client.GetAsync("/assets/note.txt");
            Assert.Equal(HttpStatusCode.OK, asset.StatusCode);
            Assert.Equal("asset body", await asset.Content.ReadAsStringAsync());

            var missing = await client.GetAsync("/missing.wasm");
            Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);

            // Encoded traversal must never escape the served root.
            var traversal = await client.GetAsync("/%2e%2e/secret.txt");
            Assert.NotEqual(HttpStatusCode.OK, traversal.StatusCode);
            var traversalRaw = await client.GetAsync("/..%2Fsecret.txt");
            Assert.NotEqual(HttpStatusCode.OK, traversalRaw.StatusCode);
        }
        finally
        {
            server.Stop();
            try { Directory.Delete(parent, recursive: true); } catch { /* best effort */ }
        }
    }

    [Fact]
    public void BrowserWasmRejectsUnsupportedPublishOptionsBeforeBuilding()
    {
        var root = NewTempDirectory("veyra-browser-options-");
        try
        {
            WriteProject(root, "import std\n\nfn main() { print(\"hi\") }\n");
            var single = Cli("publish", "--project", root, "--runtime", "browser-wasm", "--single-file");
            Assert.Equal(1, single.ExitCode);
            Assert.Contains("VEY5443", single.Err);
            Assert.Contains("browser-wasm", single.Err);

            var aot = Cli("publish", "--project", root, "--runtime", "browser-wasm", "--aot");
            Assert.Equal(1, aot.ExitCode);
            Assert.Contains("VEY5443", aot.Err);

            var unknown = Cli("publish", "--project", root, "--runtime", "wasm");
            Assert.Equal(1, unknown.ExitCode);
            Assert.Contains("VEY5442", unknown.Err);
            Assert.Contains("browser-wasm", unknown.Err);
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { /* best effort */ }
        }
    }

    [Theory]
    [InlineData("runtimes/browser-wasm/native/libraylib.a", "browser-wasm asset")]
    [InlineData("runtimes/linux-x64/native/libraylib.so", "only for other platforms")]
    public void BrowserWasmValidationRejectsNativePackageAssets(string nativeRelative, string expectedText)
    {
        var root = NewTempDirectory("veyra-browser-native-");
        try
        {
            var packageRoot = Path.Combine(root, "packages", "raylib-cs", "8.1.0");
            var nativeFile = Path.Combine(packageRoot, nativeRelative.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(nativeFile)!);
            File.WriteAllBytes(nativeFile, new byte[] { 1, 2, 3 });
            var runtimeDir = nativeRelative.Split('/')[1];
            var lockJson = JsonSerializer.Serialize(new
            {
                version = 1,
                targetFramework = "net10.0",
                packages = new Dictionary<string, object>
                {
                    ["Raylib-cs"] = new
                    {
                        version = "8.1.0",
                        sha256 = "",
                        assemblies = Array.Empty<string>(),
                        nativeAssets = new[] { nativeRelative.Replace("browser-wasm", runtimeDir) },
                    },
                },
            });
            File.WriteAllText(Path.Combine(root, "veyra.lock.json"), lockJson);
            var diagnostics = new DiagnosticBag();
            BrowserPublishService.Validate(new PipelineResult(), root, diagnostics);
            Assert.True(diagnostics.HasErrors);
            var error = Assert.Single(diagnostics.Items, d => d.Code == "VEY5444");
            Assert.Contains("Raylib-Cs", error.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Contains(expectedText, error.Message);
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { /* best effort */ }
        }
    }

    [Fact]
    public void BrowserRuntimeHelpersConvertResultsAndReportDesktopUsage()
    {
        var calls = new List<string>();
        try
        {
            Veyra.Std.Browser.Configure(
                (name, args) => { calls.Add($"string:{name}:{args}"); return "\"hello\""; },
                (name, args) => { calls.Add($"bool:{name}:{args}"); return true; },
                (name, args) => { calls.Add($"number:{name}:{args}"); return 2.5; },
                (name, args) => { calls.Add($"int:{name}:{args}"); return 42; },
                (name, args, callback) => { calls.Add($"async:{name}:{args}:{callback}"); });
            Assert.Equal("\"hello\"", Veyra.Std.Browser.call("greet", "[\"Veyra\"]"));
            Assert.Equal("hello", Veyra.Std.Browser.callText("greet", "[\"Veyra\"]"));
            Assert.Equal("hello", Veyra.Std.Browser.callText("plain"));
            Assert.True(Veyra.Std.Browser.callBool("flag", "[]"));
            Assert.Equal(2.5, Veyra.Std.Browser.callNumber("ratio", "[]"));
            Assert.Equal(42, Veyra.Std.Browser.callInt("add", "[20,22]"));
            Veyra.Std.Browser.callAsync("fetchMessage", "[]", "onMessage");
            Assert.Contains("async:fetchMessage:[]:onMessage", calls);
            Assert.Contains("string:greet:[\"Veyra\"]", calls);
            Assert.Contains("string:plain:[]", calls);
        }
        finally
        {
            // Restore the unconfigured state: desktop applications must get a clear error.
            Veyra.Std.Browser.Configure(null!, null!, null!, null!, null!);
        }
        var error = Assert.Throws<InvalidOperationException>(() => Veyra.Std.Browser.call("greet"));
        Assert.Contains("browser-wasm", error.Message);
        Assert.Contains("veyra publish --runtime browser-wasm", error.Message);
    }

    [Fact]
    public void PackageSearchBuildsNuGetQueriesAndValidatesArguments()
    {
        var uri = PackageSearch.BuildQueryUri("Raylib cs", 3);
        Assert.StartsWith(PackageSearch.DefaultSearchEndpoint + "?", uri);
        Assert.Contains("q=Raylib%20cs", uri);
        Assert.Contains("take=3", uri);
        Assert.Contains("prerelease=false", uri);
        var custom = PackageSearch.BuildQueryUri("json", 5, "https://example.test/query?semVerLevel=2.0.0");
        Assert.Contains("?semVerLevel=2.0.0&q=json", custom);

        var missing = Cli("search");
        Assert.Equal(2, missing.ExitCode);
        Assert.Contains("VEY5435", missing.Err);

        var badTake = Cli("search", "Raylib", "--take", "0");
        Assert.Equal(2, badTake.ExitCode);
        Assert.Contains("VEY5436", badTake.Err);

        var help = Cli("help", "search");
        Assert.Equal(0, help.ExitCode);
        Assert.Contains("veyra search", help.Out);
        Assert.Contains("NuGet", help.Out);
    }

    private static bool WorkloadInstalled(string host)
    {
        try
        {
            var info = new ProcessStartInfo(host)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            info.ArgumentList.Add("workload");
            info.ArgumentList.Add("list");
            using var process = Process.Start(info);
            if (process is null) return false;
            var output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
            process.WaitForExit(30000);
            return output.Contains("wasm-tools", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    [Fact]
    public void BrowserWasmPublishCreatesRealWebAssemblyAppWithAssetsAndInterop()
    {
        var root = NewTempDirectory("veyra-browser-publish-");
        try
        {
            var host = DotNetManager.ResolveDotNetHost(root);
            if (!WorkloadInstalled(host)) return; // The .NET wasm-tools workload is required for this end-to-end check.

            var project = Path.Combine(root, "BrowserApp");
            WriteProject(project,
                "import std\n\n" +
                "fn greet(name: string) -> string {\n    return \"Hello, \" + name\n}\n\n" +
                "fn add(a: int, b: int) -> int {\n    return a + b\n}\n\n" +
                "fn main() {\n    print(\"browser main\")\n    print(Assets.readText(\"note.txt\"))\n}\n",
                "[assets]\ndirectories = [\"assets\"]\n",
                new Dictionary<string, string> { ["assets/note.txt"] = "hello asset" });
            var publish = Cli("publish", "--project", project, "--runtime", "browser-wasm");
            Assert.True(publish.ExitCode == 0, "browser-wasm publish failed:\n" + publish.Out + "\n" + publish.Err);
            var output = Path.Combine(project, "publish", "browser-wasm");
            foreach (var file in new[] { "index.html", "app.js", "app.css", "assets/note.txt" })
                Assert.True(File.Exists(Path.Combine(output, file)), file);
            Assert.True(File.Exists(Path.Combine(output, "_framework", "dotnet.js")));
            Assert.True(Directory.EnumerateFiles(Path.Combine(output, "_framework"), "*.wasm").Any());
            var html = File.ReadAllText(Path.Combine(output, "index.html"));
            Assert.Contains("app.js", html);
            Assert.Contains("app.css", html);
            var js = File.ReadAllText(Path.Combine(output, "app.js"));
            Assert.Contains("VeyraApp", js);
            Assert.Contains("VeyraBridge", js);
            Assert.Contains("dotnet.js", js);
            Assert.Equal("hello asset", File.ReadAllText(Path.Combine(output, "assets", "note.txt")));
            var staging = Path.Combine(project, "obj", "publish");
            var exports = Directory.EnumerateFiles(staging, "BrowserExports.cs", SearchOption.AllDirectories).FirstOrDefault();
            if (exports is not null)
            {
                var exportSource = File.ReadAllText(exports);
                Assert.Contains("greet", exportSource);
                Assert.Contains("add", exportSource);
                Assert.Contains("JSExport", exportSource);
            }
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { /* best effort */ }
        }
    }
}
