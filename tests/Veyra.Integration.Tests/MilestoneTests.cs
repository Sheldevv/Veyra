using System.Diagnostics;
using Veyra.Cli;
using Veyra.Core.Diagnostics;
using Veyra.Core.Configuration;
using Xunit;

namespace Veyra.Integration.Tests;

public class MilestoneTests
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

    private static (bool Success, string Output, DiagnosticBag Diagnostics) CompileTemp(string mainSource, IReadOnlyDictionary<string, string>? extraFiles = null)
    {
        var directory = NewTempDirectory("veyra-ms-");
        try
        {
            var sourceFile = Path.Combine(directory, "main.vey");
            File.WriteAllText(sourceFile, mainSource);
            if (extraFiles is not null)
            {
                foreach (var pair in extraFiles)
                {
                    var path = Path.Combine(directory, pair.Key);
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    File.WriteAllText(path, pair.Value);
                }
            }
            var result = CompilerPipeline.Compile(new PipelineOptions
            {
                SourceFile = sourceFile,
                ProjectDirectory = directory,
                ProfileOverride = "Default",
                AssemblyName = "MsApp",
                RuntimeAssemblyPath = Path.Combine(AppContext.BaseDirectory, "Veyra.Runtime.dll"),
            });
            var output = "";
            if (result.Success)
            {
                var run = RunProcess(DotNetManager.ResolveDotNetHost(directory), new[] { result.OutputAssemblyPath! }, directory, extraEnvironment: null);
                Assert.True(run.ExitCode == 0, $"Program exited with {run.ExitCode}.\nstdout: {run.Stdout}\nstderr: {run.Stderr}");
                output = run.Stdout.Replace("\r\n", "\n").TrimEnd('\n');
            }
            return (result.Success, output, result.Diagnostics);
        }
        finally
        {
            try { Directory.Delete(directory, recursive: true); } catch { /* best effort */ }
        }
    }

    private static (int ExitCode, string Stdout, string Stderr) RunProcess(string fileName, IEnumerable<string> args, string workingDirectory, IDictionary<string, string>? extraEnvironment = null)
    {
        var startInfo = new ProcessStartInfo(fileName)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = workingDirectory,
        };
        foreach (var arg in args) startInfo.ArgumentList.Add(arg);
        var host = DotNetManager.ResolveDotNetHost(workingDirectory);
        startInfo.Environment["DOTNET_ROOT"] = Path.GetDirectoryName(host);
        if (extraEnvironment is not null)
            foreach (var pair in extraEnvironment) startInfo.Environment[pair.Key] = pair.Value;
        using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("Could not start " + fileName);
        var stdout = process.StandardOutput.ReadToEnd();
        var stderr = process.StandardError.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, stdout, stderr);
    }

    [Fact]
    public void LocalImportsVisibilityAndModuleDiagnosticsWork()
    {
        var main = "import \"utils.vey\"\nimport \"models/player.vey\"\n\nfn main() {\n    greet(\"Veyra\")\n    player = Player(\"Rex\")\n    print(player.name)\n}\n";
        var utils = "public fn greet(name: string) {\n    print(`Hello, ${name}!`)\n}\nprivate fn secret() -> int {\n    return 1\n}\n";
        var player = "public class Player(name: string) {\n    health = 100\n}\n";
        var extra = new Dictionary<string, string> { ["utils.vey"] = utils, ["models/player.vey"] = player };
        var valid = CompileTemp(main, extra);
        Assert.True(valid.Success, string.Join("\n", valid.Diagnostics.Items.Select(d => d.Format())));
        Assert.Equal("Hello, Veyra!\nRex", valid.Output);

        // A private declaration is not accessible from another file.
        var badPrivate = CompileTemp("import \"utils.vey\"\nsecret()\n", extra);
        Assert.False(badPrivate.Success);
        Assert.Contains(badPrivate.Diagnostics.Items, d => d.Code == "VEY3006");

        // Missing imports produce a clear diagnostic.
        var missing = CompileTemp("import \"nope.vey\"\n", null);
        Assert.False(missing.Success);
        Assert.Contains(missing.Diagnostics.Items, d => d.Code == "VEY5206");

        // Circular imports are detected.
        var cycle = CompileTemp("import \"a.vey\"\n", new Dictionary<string, string> { ["a.vey"] = "import \"b.vey\"\n", ["b.vey"] = "import \"a.vey\"\n" });
        Assert.False(cycle.Success);
        Assert.Contains(cycle.Diagnostics.Items, d => d.Code == "VEY5207");
    }

    [Fact]
    public void StaticMembersNamespacesAndDynamicOperatorsRun()
    {
        var source = string.Join("\n", new[]
        {
            "class MathUtils {",
            "    static const PI: double = 3.141592653589793",
            "    static count: int = 0",
            "    static fn square(value: int) -> int {",
            "        count += 1",
            "        return value * value",
            "    }",
            "}",
            "namespace MyGame.Math {",
            "    fn clamp(value: int, min: int, max: int) -> int {",
            "        if value < min { return min }",
            "        if value > max { return max }",
            "        return value",
            "    }",
            "}",
            "import MyGame.Math",
            "print(MathUtils.PI)",
            "print(MathUtils.square(5), MathUtils.count)",
            "print(clamp(120, 0, 100), MyGame.Math.clamp(5, 1, 3))",
            "value: dynamic = 6",
            "value = value | 2",
            "value = value & 3",
            "value = value ^ 1",
            "value = value << 2",
            "value = value >> 1",
            "print(value)",
            "value = 10",
            "value += 5",
            "value *= 2",
            "value /= 5",
            "value %= 4",
            "value |= 8",
            "value &= 11",
            "value ^= 1",
            "value <<= 2",
            "value >>= 1",
            "print(value)",
            "try {",
            "    bad: dynamic = 5",
            "    bad = bad & \"x\"",
            "} catch (Error err) {",
            "    print(\"caught\")",
            "}",
        });
        var result = CompileTemp(source);
        Assert.True(result.Success, string.Join("\n", result.Diagnostics.Items.Select(d => d.Format())));
        Assert.Equal("3.141592653589793\n25 1\n100 3\n6\n22\ncaught", result.Output);
    }

    [Fact]
    public void StructFieldDefaultsFillOmittedArguments()
    {
        var source = "struct Config {\n    retries: int = 3\n    name: string = \"default\"\n}\na: Config = Config()\nb = Config(5)\nc = Config(7, \"custom\")\nprint(a.retries, a.name)\nprint(b.retries, b.name)\nprint(c.retries, c.name)\n";
        var result = CompileTemp(source);
        Assert.True(result.Success, string.Join("\n", result.Diagnostics.Items.Select(d => d.Format())));
        Assert.Equal("3 default\n5 default\n7 custom", result.Output);
    }

    [Fact]
    public void DebugReleaseBuildsProduceRunnableAppHostsAndCachesCompilation()
    {
        var root = NewTempDirectory("veyra-ms-build-");
        var originalHome = Environment.GetEnvironmentVariable("VEYRA_HOME");
        var originalCwd = Directory.GetCurrentDirectory();
        try
        {
            Environment.SetEnvironmentVariable("VEYRA_HOME", Path.Combine(root, "home"));
            Directory.SetCurrentDirectory(root);
            Assert.Equal(0, Cli("new", "app").ExitCode);
            var project = Path.Combine(root, "app");
            Directory.SetCurrentDirectory(project);

            var firstCheck = Cli("check", "--verbose");
            Assert.Equal(0, firstCheck.ExitCode);
            var secondCheck = Cli("check", "--verbose");
            Assert.Equal(0, secondCheck.ExitCode);
            Assert.Contains("Compilation reused from cache", secondCheck.Out);
            Assert.Contains("reused from cache", secondCheck.Out);

            // Changing a source file invalidates the cache.
            File.AppendAllText(Path.Combine(project, "src", "main.vey"), "\n");
            var changedCheck = Cli("check", "--verbose");
            Assert.Equal(0, changedCheck.ExitCode);
            Assert.DoesNotContain("Compilation reused from cache", changedCheck.Out);

            // Corrupted cache data is ignored and rebuilt.
            foreach (var cacheFile in Directory.EnumerateFiles(Path.Combine(project, "obj", "veyra-cache"), "*.json"))
                File.WriteAllText(cacheFile, "{ not valid json");
            var afterCorrupt = Cli("check");
            Assert.Equal(0, afterCorrupt.ExitCode);

            var debug = Cli("build", "--verbose");
            Assert.True(debug.ExitCode == 0, debug.Err);
            Assert.Contains("Built app (Debug)", debug.Out);
            var debugDir = Path.Combine(project, "build", "debug");
            var debugHost = Path.Combine(debugDir, OperatingSystem.IsWindows() ? "app.exe" : "app");
            Assert.True(File.Exists(debugHost), "Debug apphost was not produced.");
            Assert.True(File.Exists(Path.Combine(debugDir, "app.dll")));
            Assert.True(File.Exists(Path.Combine(debugDir, "app.deps.json")));
            Assert.True(File.Exists(Path.Combine(debugDir, "app.runtimeconfig.json")));
            Assert.True(File.Exists(Path.Combine(debugDir, "Veyra.Runtime.dll")));
            var debugRun = RunProcess(debugHost, Array.Empty<string>(), project);
            Assert.True(debugRun.ExitCode == 0, debugRun.Stderr);
            Assert.Equal("Hello, Veyra!", debugRun.Stdout.Trim());

            // Second build reuses cached frontend/codegen output.
            var rebuild = Cli("build", "--verbose");
            Assert.Equal(0, rebuild.ExitCode);
            Assert.Contains("Compilation reused from cache", rebuild.Out);

            var release = Cli("build", "--release", "--verbose");
            Assert.True(release.ExitCode == 0, release.Err);
            var releaseDir = Path.Combine(project, "build", "release");
            var releaseHost = Path.Combine(releaseDir, OperatingSystem.IsWindows() ? "app.exe" : "app");
            Assert.True(File.Exists(releaseHost), "Release apphost was not produced.");
            Assert.False(File.Exists(Path.Combine(releaseDir, "app.pdb")), "Release build should not include application debug symbols.");
            var releaseRun = RunProcess(releaseHost, Array.Empty<string>(), project);
            Assert.True(releaseRun.ExitCode == 0, releaseRun.Stderr);
            Assert.Equal("Hello, Veyra!", releaseRun.Stdout.Trim());

            // A failing build removes stale configuration output.
            File.WriteAllText(Path.Combine(project, "src", "main.vey"), "broken syntax ???\n");
            var failed = Cli("build");
            Assert.NotEqual(0, failed.ExitCode);
            Assert.False(Directory.Exists(debugDir), "Failed debug build left stale output behind.");

            Assert.Equal(0, Cli("clean").ExitCode);
            Assert.False(Directory.Exists(Path.Combine(project, "obj")));
        }
        finally
        {
            Directory.SetCurrentDirectory(originalCwd);
            Environment.SetEnvironmentVariable("VEYRA_HOME", originalHome);
            try { Directory.Delete(root, recursive: true); } catch { /* best effort */ }
        }
    }

    [Fact]
    public void PublishSupportsRuntimeSelectionModesAndPreservesUnrelatedFiles()
    {
        var root = NewTempDirectory("veyra-ms-publish-");
        var originalHome = Environment.GetEnvironmentVariable("VEYRA_HOME");
        var originalCwd = Directory.GetCurrentDirectory();
        try
        {
            Environment.SetEnvironmentVariable("VEYRA_HOME", Path.Combine(root, "home"));
            Directory.SetCurrentDirectory(root);
            Assert.Equal(0, Cli("new", "pubapp").ExitCode);
            var project = Path.Combine(root, "pubapp");
            Directory.SetCurrentDirectory(project);

            var invalid = Cli("publish", "--runtime", "amiga-68k");
            Assert.NotEqual(0, invalid.ExitCode);
            Assert.Contains("VEY5442", invalid.Err);
            Assert.False(Directory.Exists(Path.Combine(project, "publish", "amiga-68k")));

            // Framework-dependent, runtime-specific publish into publish/<rid>/.
            var linuxDir = Path.Combine(project, "publish", "linux-x64");
            Directory.CreateDirectory(linuxDir);
            File.WriteAllText(Path.Combine(linuxDir, "keep.txt"), "keep");
            var linux = Cli("publish", "--runtime", "linux-x64", "--framework-dependent");
            Assert.True(linux.ExitCode == 0, linux.Err);
            Assert.Contains("framework-dependent", linux.Out);
            Assert.True(File.Exists(Path.Combine(linuxDir, "keep.txt")), "Existing unrelated publish output was removed.");
            if (!OperatingSystem.IsWindows())
            {
                var hostPath = Path.Combine(linuxDir, "pubapp");
                Assert.True(File.Exists(hostPath));
                var run = RunProcess(hostPath, Array.Empty<string>(), project);
                Assert.True(run.ExitCode == 0, run.Stderr);
                Assert.Equal("Hello, Veyra!", run.Stdout.Trim());
            }

            // Cross-platform Windows publish produces a .exe apphost.
            var winDir = Path.Combine(project, "publish-win");
            var win = Cli("publish", "--runtime", "win-x64", "--framework-dependent", "-o", winDir);
            Assert.True(win.ExitCode == 0, win.Err);
            Assert.True(File.Exists(Path.Combine(winDir, "pubapp.exe")));

            // Self-contained single-file publish produces one runnable executable.
            var singleDir = Path.Combine(project, "publish-single");
            var single = Cli("publish", "--runtime", "linux-x64", "--self-contained", "--single-file", "-o", singleDir);
            Assert.True(single.ExitCode == 0, single.Err);
            var singleHost = Path.Combine(singleDir, "pubapp");
            Assert.True(File.Exists(singleHost));
            Assert.False(File.Exists(Path.Combine(singleDir, "pubapp.dll")), "Single-file publish should not emit a managed app dll.");
            if (!OperatingSystem.IsWindows())
            {
                var run = RunProcess(singleHost, Array.Empty<string>(), project);
                Assert.True(run.ExitCode == 0, run.Stderr);
                Assert.Equal("Hello, Veyra!", run.Stdout.Trim());
            }
        }
        finally
        {
            Directory.SetCurrentDirectory(originalCwd);
            Environment.SetEnvironmentVariable("VEYRA_HOME", originalHome);
            try { Directory.Delete(root, recursive: true); } catch { /* best effort */ }
        }
    }
}
