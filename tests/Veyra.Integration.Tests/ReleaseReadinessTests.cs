using System.Diagnostics;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Veyra.Cli;
using Veyra.Core;
using Veyra.Core.Configuration;
using Veyra.Core.Diagnostics;
using Xunit;

namespace Veyra.Integration.Tests;

/// <summary>End-to-end tests for project assets, multi-runtime publishing, CLI validation and release packaging metadata.</summary>
public class ReleaseReadinessTests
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

    private static string ProjectToml(string name, string? extra = null) =>
        "[project]\n" +
        $"name = \"{name}\"\n" +
        "version = \"0.1.0\"\n" +
        "entry = \"src/main.vey\"\n\n" +
        "[language]\n" +
        "profile = \"Default\"\n\n" +
        "[build]\n" +
        "target = \"executable\"\n" +
        "configuration = \"Debug\"\n" +
        "sources = [\"src\"]\n\n" +
        (extra ?? "");

    private static string CreateProject(string parent, string name, string source, IReadOnlyDictionary<string, string>? files = null, string? extraToml = null)
    {
        var project = Path.Combine(parent, name);
        Directory.CreateDirectory(Path.Combine(project, "src"));
        File.WriteAllText(Path.Combine(project, "src", "main.vey"), source);
        File.WriteAllText(Path.Combine(project, "veyra.toml"), ProjectToml(name, extraToml));
        if (files is not null)
        {
            foreach (var pair in files)
            {
                var path = Path.Combine(project, pair.Key);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, pair.Value);
            }
        }
        return project;
    }

    private static (int ExitCode, string Stdout, string Stderr) RunProcess(string fileName, IEnumerable<string> args, string workingDirectory)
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
        using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("Could not start " + fileName);
        var stdout = process.StandardOutput.ReadToEnd();
        var stderr = process.StandardError.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, stdout.Replace("\r\n", "\n").TrimEnd('\n'), stderr.Replace("\r\n", "\n").TrimEnd('\n'));
    }

    private static string? FindGcc()
    {
        foreach (var directory in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            var candidate = Path.Combine(directory, OperatingSystem.IsWindows() ? "gcc.exe" : "gcc");
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    private static string BuildManagedFixture(string directory, string assemblyName, string source)
    {
        var tree = CSharpSyntaxTree.ParseText(source);
        var references = new List<MetadataReference>();
        string[] referencePaths = Array.Empty<string>();
        var host = DotNetManager.ResolveDotNetHost(directory);
        var dotnetRoot = Path.GetDirectoryName(host);
        if (!string.IsNullOrEmpty(dotnetRoot))
        {
            var refPackRoot = Path.Combine(dotnetRoot, "packs", "Microsoft.NETCore.App.Ref");
            if (Directory.Exists(refPackRoot))
            {
                var latest = Directory.EnumerateDirectories(refPackRoot)
                    .Select(d => (Path: d, Version: Version.TryParse(Path.GetFileName(d), out var v) ? v : null))
                    .Where(x => x.Version is not null)
                    .OrderByDescending(x => x.Version)
                    .Select(x => Path.Combine(x.Path, "ref", "net10.0"))
                    .FirstOrDefault(Directory.Exists);
                if (latest is not null)
                    referencePaths = Directory.EnumerateFiles(latest, "*.dll").ToArray();
            }
        }
        if (referencePaths.Length == 0)
        {
            var tpa = AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") as string;
            if (!string.IsNullOrEmpty(tpa))
                referencePaths = tpa.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);
        }
        foreach (var path in referencePaths) references.Add(MetadataReference.CreateFromFile(path));
        var compilation = CSharpCompilation.Create(
            assemblyName,
            new[] { tree },
            references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var dllPath = Path.Combine(directory, assemblyName + ".dll");
        var emit = compilation.Emit(dllPath);
        Assert.True(emit.Success, string.Join("\n", emit.Diagnostics.Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)));
        return dllPath;
    }

    private static bool HasDiagnostic(DiagnosticBag diagnostics, string code) =>
        diagnostics.Items.Any(d => d.Code == code);

    [Fact]
    public void AssetManifestParsingAndDiscoveryValidateConfiguration()
    {
        var root = NewTempDirectory("veyra-asset-manifest-");
        var originalHome = Environment.GetEnvironmentVariable("VEYRA_HOME");
        var originalCwd = Directory.GetCurrentDirectory();
        try
        {
            Environment.SetEnvironmentVariable("VEYRA_HOME", Path.Combine(root, "home"));
            var project = CreateProject(root, "assetapp", "print(1)\n", new Dictionary<string, string>
            {
                ["assets/textures/player.png"] = "png",
                ["assets/sounds/beep.txt"] = "beep",
                ["assets/obj/junk.dll"] = "junk",
                ["assets/bin/junk.dll"] = "junk",
                ["assets/notes.vey"] = "print(1)",
                ["assets/.hidden"] = "hidden",
                ["assets/.gitkeep"] = "",
                ["assets/.git/config"] = "git",
                ["extra/credits.txt"] = "credits",
            }, "[assets]\ndirectories = [\"assets\"]\nfiles = [\"extra/credits.txt\"]\n");

            var bag = new DiagnosticBag();
            var manifest = VeyraManifest.Parse(File.ReadAllText(Path.Combine(project, "veyra.toml")), Path.Combine(project, "veyra.toml"), bag);
            Assert.NotNull(manifest);
            Assert.True(manifest!.HasAssets);
            Assert.Equal(new[] { "assets" }, manifest.AssetDirectories);
            Assert.Equal(new[] { "extra/credits.txt" }, manifest.AssetFiles);
            Assert.False(bag.HasErrors, string.Join("\n", bag.Items.Select(d => d.Format())));
            // Manifest round trip preserves the asset configuration.
            var roundTrip = VeyraManifest.Parse(manifest.ToToml(), Path.Combine(project, "veyra.toml"), new DiagnosticBag());
            Assert.NotNull(roundTrip);
            Assert.Equal(new[] { "assets" }, roundTrip!.AssetDirectories);
            Assert.Equal(new[] { "extra/credits.txt" }, roundTrip.AssetFiles);

            var assets = AssetManager.Discover(project, manifest, bag);
            Assert.False(bag.HasErrors, string.Join("\n", bag.Items.Select(d => d.Format())));
            Assert.Equal(new[] { "extra/credits.txt", "sounds/beep.txt", "textures/player.png" }, assets.Select(a => a.Key).ToArray());
            Assert.All(assets, a => Assert.True(File.Exists(a.SourcePath)));

            // Invalid value types in the manifest are rejected.
            var invalidType = new DiagnosticBag();
            VeyraManifest.Parse(ProjectToml("bad", "[assets]\ndirectories = \"assets\"\nfiles = [1]\n"), Path.Combine(project, "veyra.toml"), invalidType);
            Assert.True(HasDiagnostic(invalidType, "VEY5456"), string.Join("\n", invalidType.Items.Select(d => d.Format())));

            // Missing paths, outside paths, wrong entry kinds and development artifacts give useful diagnostics.
            var missingBag = new DiagnosticBag();
            var missingManifest = new VeyraManifest { AssetDirectories = new() { "missing-dir" }, AssetFiles = new() { "missing.txt" } };
            AssetManager.Discover(project, missingManifest, missingBag);
            Assert.True(HasDiagnostic(missingBag, "VEY5450"));
            Assert.True(HasDiagnostic(missingBag, "VEY5451"));

            var invalidBag = new DiagnosticBag();
            var invalidManifest = new VeyraManifest
            {
                AssetDirectories = new() { "../outside", "src" },
                AssetFiles = new() { "/etc/passwd", "assets/not-a-file?unused" },
            };
            AssetManager.Discover(project, invalidManifest, invalidBag);
            Assert.True(HasDiagnostic(invalidBag, "VEY5452"));
            Assert.True(HasDiagnostic(invalidBag, "VEY5454"));

            var artifactBag = new DiagnosticBag();
            var artifactManifest = new VeyraManifest { AssetFiles = new() { "src/main.vey", "assets" } };
            AssetManager.Discover(project, artifactManifest, artifactBag);
            Assert.True(HasDiagnostic(artifactBag, "VEY5455"));
            Assert.True(HasDiagnostic(artifactBag, "VEY5454"));

            // Two directories mapping different sources to the same key are a conflict.
            var conflictProject = CreateProject(root, "conflict", "print(1)\n", new Dictionary<string, string>
            {
                ["one/same.txt"] = "a",
                ["two/same.txt"] = "b",
            }, "[assets]\ndirectories = [\"one\", \"two\"]\n");
            var conflictBag = new DiagnosticBag();
            var conflictManifest = VeyraManifest.Load(Path.Combine(conflictProject, "veyra.toml"), new DiagnosticBag())!;
            AssetManager.Discover(conflictProject, conflictManifest, conflictBag);
            Assert.True(HasDiagnostic(conflictBag, "VEY5453"), string.Join("\n", conflictBag.Items.Select(d => d.Format())));
        }
        finally
        {
            Directory.SetCurrentDirectory(originalCwd);
            Environment.SetEnvironmentVariable("VEYRA_HOME", originalHome);
            try { Directory.Delete(root, recursive: true); } catch { /* best effort */ }
        }
    }

    [Fact]
    public void AssetsWorkInDebugReleaseBuildsAndIncrementalChanges()
    {
        var root = NewTempDirectory("veyra-assets-build-");
        var originalHome = Environment.GetEnvironmentVariable("VEYRA_HOME");
        var originalCwd = Directory.GetCurrentDirectory();
        try
        {
            Environment.SetEnvironmentVariable("VEYRA_HOME", Path.Combine(root, "home"));
            var project = CreateProject(root, "assetapp",
                "import std\n" +
                "print(Assets.exists(\"textures/player.png\"))\n" +
                "print(Assets.exists(\"missing.bin\"))\n" +
                "print(Assets.readText(\"sounds/beep.txt\"))\n" +
                "print(Assets.readText(\"extra/credits.txt\"))\n" +
                "path = Assets.load(\"textures/player.png\")\n" +
                "print(readFile(path))\n" +
                "try {\n" +
                "    Assets.load(\"missing.bin\")\n" +
                "} catch (Error e) {\n" +
                "    print(\"missing-asset-error\")\n" +
                "}\n",
                new Dictionary<string, string>
                {
                    ["assets/textures/player.png"] = "PNG-ONE",
                    ["assets/sounds/beep.txt"] = "beep",
                    ["assets/notes.vey"] = "source-file-should-not-copy",
                    ["extra/credits.txt"] = "credits",
                },
                "[assets]\ndirectories = [\"assets\"]\nfiles = [\"extra/credits.txt\"]\n");
            Directory.SetCurrentDirectory(project);

            var check = Cli("check");
            Assert.True(check.ExitCode == 0, check.Err);
            var build = Cli("build");
            Assert.True(build.ExitCode == 0, build.Err);
            Assert.Contains("Included 3 asset file(s).", build.Out);
            var debugDir = Path.Combine(project, "build", "debug");
            Assert.Equal("PNG-ONE", File.ReadAllText(Path.Combine(debugDir, "textures", "player.png")));
            Assert.Equal("beep", File.ReadAllText(Path.Combine(debugDir, "sounds", "beep.txt")));
            Assert.Equal("credits", File.ReadAllText(Path.Combine(debugDir, "extra", "credits.txt")));
            Assert.False(File.Exists(Path.Combine(debugDir, "notes.vey")));
            Assert.False(File.Exists(Path.Combine(debugDir, ".gitkeep")));

            var host = SdkBuild.HostExecutablePath(debugDir, "assetapp");
            var run = RunProcess(host, Array.Empty<string>(), project);
            Assert.True(run.ExitCode == 0, run.Stderr);
            Assert.Equal("true\nfalse\nbeep\ncredits\nPNG-ONE\nmissing-asset-error", run.Stdout);

            // Unchanged rebuild reuses compilation and does not rewrite unchanged assets.
            var assetPath = Path.Combine(debugDir, "textures", "player.png");
            var before = File.GetLastWriteTimeUtc(assetPath);
            var rebuild = Cli("build", "--verbose");
            Assert.True(rebuild.ExitCode == 0, rebuild.Err);
            Assert.Contains("Compilation reused from cache", rebuild.Out);
            Assert.Equal(before, File.GetLastWriteTimeUtc(assetPath));

            // Changing an asset invalidates the cache and copies the new content.
            File.WriteAllText(Path.Combine(project, "assets", "textures", "player.png"), "PNG-TWO-UPDATED");
            var changed = Cli("build", "--verbose");
            Assert.True(changed.ExitCode == 0, changed.Err);
            Assert.DoesNotContain("Compilation reused from cache", changed.Out);
            Assert.Equal("PNG-TWO-UPDATED", File.ReadAllText(assetPath));
            var changedRun = RunProcess(host, Array.Empty<string>(), project);
            Assert.True(changedRun.ExitCode == 0, changedRun.Stderr);
            Assert.Contains("PNG-TWO-UPDATED", changedRun.Stdout);

            // Release builds include loose assets and load them from the assembly.
            var release = Cli("build", "--release");
            Assert.True(release.ExitCode == 0, release.Err);
            var releaseDir = Path.Combine(project, "build", "release");
            Assert.Equal("PNG-TWO-UPDATED", File.ReadAllText(Path.Combine(releaseDir, "textures", "player.png")));
            var releaseRun = RunProcess(SdkBuild.HostExecutablePath(releaseDir, "assetapp"), Array.Empty<string>(), project);
            Assert.True(releaseRun.ExitCode == 0, releaseRun.Stderr);
            Assert.Contains("PNG-TWO-UPDATED", releaseRun.Stdout);

            // Missing assets produce a diagnosed build failure instead of being silently omitted.
            Directory.Delete(Path.Combine(project, "assets"), recursive: true);
            var missing = Cli("check");
            Assert.NotEqual(0, missing.ExitCode);
            Assert.Contains("VEY5450", missing.Err);
            var failedBuild = Cli("build");
            Assert.NotEqual(0, failedBuild.ExitCode);
            Assert.Contains("VEY5450", failedBuild.Err);
        }
        finally
        {
            Directory.SetCurrentDirectory(originalCwd);
            Environment.SetEnvironmentVariable("VEYRA_HOME", originalHome);
            try { Directory.Delete(root, recursive: true); } catch { /* best effort */ }
        }
    }

    [Fact]
    public void SingleFilePublishLoadsEmbeddedAssetsWithoutLooseFiles()
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsWindows() && !OperatingSystem.IsMacOS()) return;
        var root = NewTempDirectory("veyra-assets-single-");
        var originalHome = Environment.GetEnvironmentVariable("VEYRA_HOME");
        var originalCwd = Directory.GetCurrentDirectory();
        try
        {
            Environment.SetEnvironmentVariable("VEYRA_HOME", Path.Combine(root, "home"));
            var project = CreateProject(root, "singleapp",
                "import std\n" +
                "print(Assets.exists(\"textures/player.png\"))\n" +
                "print(Assets.readText(\"sounds/beep.txt\"))\n" +
                "path = Assets.load(\"textures/player.png\")\n" +
                "print(readFile(path))\n",
                new Dictionary<string, string>
                {
                    ["assets/textures/player.png"] = "SINGLE-PNG",
                    ["assets/sounds/beep.txt"] = "single-beep",
                },
                "[assets]\ndirectories = [\"assets\"]\n");
            Directory.SetCurrentDirectory(project);
            var runtime = SdkBuild.CurrentHostRuntime();
            var output = Path.Combine(root, "single output");
            var publish = Cli("publish", "--runtime", runtime, "--self-contained", "--single-file", "-o", output);
            Assert.True(publish.ExitCode == 0, publish.Err + publish.Out);
            var host = SdkBuild.HostExecutablePath(output, "singleapp", runtime);
            Assert.True(File.Exists(host), "Single-file executable was not produced.");
            var files = Directory.EnumerateFiles(output, "*", SearchOption.AllDirectories).Select(Path.GetFileName).ToList();
            Assert.Equal(new[] { Path.GetFileName(host) }, files);

            // Remove the source assets and run the executable from another directory.
            Directory.Delete(Path.Combine(project, "assets"), recursive: true);
            var elsewhere = Path.Combine(root, "elsewhere");
            Directory.CreateDirectory(elsewhere);
            var run = RunProcess(host, Array.Empty<string>(), elsewhere);
            Assert.True(run.ExitCode == 0, run.Stderr);
            Assert.Equal("true\nsingle-beep\nSINGLE-PNG", run.Stdout);
        }
        finally
        {
            Directory.SetCurrentDirectory(originalCwd);
            Environment.SetEnvironmentVariable("VEYRA_HOME", originalHome);
            try { Directory.Delete(root, recursive: true); } catch { /* best effort */ }
        }
    }

    [Fact]
    public void PublishAllRuntimesSingleFileProducesAllTargets()
    {
        var root = NewTempDirectory("veyra-publish-all-");
        var originalHome = Environment.GetEnvironmentVariable("VEYRA_HOME");
        var originalCwd = Directory.GetCurrentDirectory();
        try
        {
            Environment.SetEnvironmentVariable("VEYRA_HOME", Path.Combine(root, "home"));
            var project = CreateProject(root, "allapp", "print(\"all-targets\")\n", new Dictionary<string, string>
            {
                ["assets/data.txt"] = "data",
            }, "[assets]\ndirectories = [\"assets\"]\n");
            Directory.SetCurrentDirectory(project);
            var publish = Cli("publish", "--runtime", "all", "--framework-dependent", "--single-file");
            Assert.True(publish.ExitCode == 0, publish.Err + publish.Out);
            Assert.Equal(new[] { "win-x64", "win-arm64", "linux-x64", "linux-arm64", "osx-x64", "osx-arm64" }, PublishService.AllRuntimes);
            Assert.Contains("Publish summary:", publish.Out);
            Assert.Contains("Published 6 of 6 target(s).", publish.Out);
            foreach (var runtime in PublishService.AllRuntimes)
            {
                Assert.Contains($"{runtime}: succeeded", publish.Out);
                var directory = Path.Combine(project, "publish", runtime);
                Assert.True(Directory.Exists(directory), $"Missing publish directory for {runtime}.");
                var host = SdkBuild.HostExecutablePath(directory, "allapp", runtime);
                Assert.True(File.Exists(host), $"Missing executable for {runtime}: {host}");
                var files = Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories).Select(Path.GetFileName).ToList();
                Assert.Equal(new[] { Path.GetFileName(host) }, files);
            }
            // The host target can actually run.
            var hostRuntime = SdkBuild.CurrentHostRuntime();
            if (PublishService.AllRuntimes.Contains(hostRuntime))
            {
                var host = SdkBuild.HostExecutablePath(Path.Combine(project, "publish", hostRuntime), "allapp", hostRuntime);
                var run = RunProcess(host, Array.Empty<string>(), root);
                Assert.True(run.ExitCode == 0, run.Stderr);
                Assert.Equal("all-targets", run.Stdout);
            }
        }
        finally
        {
            Directory.SetCurrentDirectory(originalCwd);
            Environment.SetEnvironmentVariable("VEYRA_HOME", originalHome);
            try { Directory.Delete(root, recursive: true); } catch { /* best effort */ }
        }
    }

    [Fact]
    public void PublishBatchContinuesAfterFailuresAndReportsSummary()
    {
        var called = new List<string>();
        var stdout = new StringWriter();
        var exitCode = PublishService.RunBatch(new[] { "win-x64", "linux-x64", "osx-arm64" }, runtime =>
        {
            called.Add(runtime);
            return runtime == "linux-x64"
                ? new PublishAttempt(runtime, false, null)
                : new PublishAttempt(runtime, true, "/out/" + runtime);
        }, stdout);
        Assert.Equal(1, exitCode);
        Assert.Equal(new[] { "win-x64", "linux-x64", "osx-arm64" }, called);
        var text = stdout.ToString();
        Assert.Contains("Publish summary:", text);
        Assert.Contains("win-x64: succeeded -> /out/win-x64", text);
        Assert.Contains("linux-x64: FAILED", text);
        Assert.Contains("osx-arm64: succeeded -> /out/osx-arm64", text);
        Assert.Contains("Published 2 of 3 target(s); 1 target(s) failed.", text);

        var okOut = new StringWriter();
        var ok = PublishService.RunBatch(new[] { "win-x64" }, runtime => new PublishAttempt(runtime, true, "/out/win-x64"), okOut);
        Assert.Equal(0, ok);
        Assert.Contains("Published 1 of 1 target(s).", okOut.ToString());

        // An exception in one target is reported and does not stop later targets.
        var exceptionOut = new StringWriter();
        var exceptionExit = PublishService.RunBatch(new[] { "win-x64", "linux-x64" }, runtime =>
        {
            if (runtime == "win-x64") throw new InvalidOperationException("boom");
            return new PublishAttempt(runtime, true, "/out/linux-x64");
        }, exceptionOut);
        Assert.Equal(1, exceptionExit);
        Assert.Contains("linux-x64: succeeded", exceptionOut.ToString());
        Assert.Contains("VEY5441", exceptionOut.ToString());
    }

    [Fact]
    public void NativePackageAssetsArePlatformSpecificAndWorkInSingleFilePublish()
    {
        if (!OperatingSystem.IsLinux()) return;
        var gcc = FindGcc();
        if (gcc is null) return;

        var root = NewTempDirectory("veyra-native-publish-");
        var originalHome = Environment.GetEnvironmentVariable("VEYRA_HOME");
        var originalCwd = Directory.GetCurrentDirectory();
        try
        {
            Environment.SetEnvironmentVariable("VEYRA_HOME", Path.Combine(root, "home"));
            var packagesDir = Path.Combine(root, "packages-build");
            Directory.CreateDirectory(packagesDir);
            var fixtureDll = BuildManagedFixture(packagesDir, "Native.Pkg",
                "namespace NativePkg { public static class Api { public static string Marker() => \"fixture-ok\"; } }");
            var project = CreateProject(root, "nativeapp",
                "import \"native.h\" @link(\"nativepkg\")\n" +
                "import NativePkg\n" +
                "print(NativePkg.Api.Marker())\n" +
                "print(native_add(2, 3))\n",
                new Dictionary<string, string>
                {
                    ["native.h"] = "int native_add(int a, int b);\n",
                    ["native.c"] = "int native_add(int a, int b) { return a + b; }\n",
                },
                "[packages]\nlocal = \"pkgsrc\"\n");
            var packageRoot = Path.Combine(project, "pkgsrc", "Native.Pkg", "1.0.0");
            Directory.CreateDirectory(packageRoot);
            File.Copy(fixtureDll, Path.Combine(packageRoot, "Native.Pkg.dll"));
            var linuxNative = Path.Combine(packageRoot, "runtimes", "linux-x64", "native");
            Directory.CreateDirectory(linuxNative);
            var compile = RunProcess(gcc, new[]
            {
                "-shared", "-fPIC", "-o", Path.Combine(linuxNative, "libnativepkg.so"),
                Path.Combine(project, "native.c"),
            }, project);
            Assert.True(compile.ExitCode == 0, compile.Stderr);
            void Stub(string rid, string fileName)
            {
                var directory = Path.Combine(packageRoot, "runtimes", rid, "native");
                Directory.CreateDirectory(directory);
                File.WriteAllText(Path.Combine(directory, fileName), "stub-" + rid);
            }
            Stub("win-x64", "nativepkg.dll");
            Stub("win-arm64", "nativepkg.dll");
            Stub("linux-arm64", "libnativepkg.so");
            Stub("osx-x64", "libnativepkg.dylib");
            Stub("osx-arm64", "libnativepkg.dylib");

            Directory.SetCurrentDirectory(project);
            var add = Cli("add", "Native.Pkg@1.0.0");
            Assert.True(add.ExitCode == 0, add.Err + add.Out);

            var winOut = Path.Combine(root, "publish-win");
            var win = Cli("publish", "--runtime", "win-x64", "--framework-dependent", "-o", winOut);
            Assert.True(win.ExitCode == 0, win.Err + win.Out);
            Assert.True(File.Exists(Path.Combine(winOut, "nativepkg.dll")));
            Assert.False(File.Exists(Path.Combine(winOut, "libnativepkg.so")));
            Assert.False(File.Exists(Path.Combine(winOut, "libnativepkg.dylib")));

            var linuxOut = Path.Combine(root, "publish-linux");
            var linux = Cli("publish", "--runtime", "linux-x64", "--framework-dependent", "-o", linuxOut);
            Assert.True(linux.ExitCode == 0, linux.Err + linux.Out);
            Assert.True(File.Exists(Path.Combine(linuxOut, "libnativepkg.so")));
            Assert.False(File.Exists(Path.Combine(linuxOut, "nativepkg.dll")));

            var singleOut = Path.Combine(root, "publish-single");
            var single = Cli("publish", "--runtime", "linux-x64", "--self-contained", "--single-file", "-o", singleOut);
            Assert.True(single.ExitCode == 0, single.Err + single.Out);
            var host = Path.Combine(singleOut, "nativeapp");
            Assert.True(File.Exists(host));
            Assert.Equal(new[] { "nativeapp" }, Directory.EnumerateFiles(singleOut, "*", SearchOption.AllDirectories).Select(Path.GetFileName).ToArray());
            var elsewhere = Path.Combine(root, "elsewhere");
            Directory.CreateDirectory(elsewhere);
            var run = RunProcess(host, Array.Empty<string>(), elsewhere);
            Assert.True(run.ExitCode == 0, run.Stderr);
            Assert.Equal("fixture-ok\n5", run.Stdout);
        }
        finally
        {
            Directory.SetCurrentDirectory(originalCwd);
            Environment.SetEnvironmentVariable("VEYRA_HOME", originalHome);
            try { Directory.Delete(root, recursive: true); } catch { /* best effort */ }
        }
    }

    [Fact]
    public void CliValidatesArgumentsAndHandlesProjectPathsWithSpaces()
    {
        var root = NewTempDirectory("veyra-cli polish-");
        var originalHome = Environment.GetEnvironmentVariable("VEYRA_HOME");
        var originalCwd = Directory.GetCurrentDirectory();
        try
        {
            Environment.SetEnvironmentVariable("VEYRA_HOME", Path.Combine(root, "home"));
            Directory.SetCurrentDirectory(root);

            var help = Cli("help");
            Assert.Equal(0, help.ExitCode);
            Assert.Contains("publish [--runtime <rid>|all]", help.Out);
            var publishHelp = Cli("help", "publish");
            Assert.Equal(0, publishHelp.ExitCode);
            Assert.Contains("all", publishHelp.Out);
            Assert.Contains("--single-file", publishHelp.Out);

            var newProject = Cli("new", "spaceapp");
            Assert.True(newProject.ExitCode == 0, newProject.Err);
            Assert.Contains("assets/", newProject.Out);
            Assert.True(File.Exists(Path.Combine(root, "spaceapp", "veyra.toml")));
            Assert.True(Directory.Exists(Path.Combine(root, "spaceapp", "assets")));
            var project = Path.Combine(root, "spaceapp");
            Directory.SetCurrentDirectory(project);

            var missingRuntime = Cli("publish", "--runtime");
            Assert.Equal(2, missingRuntime.ExitCode);
            Assert.Contains("VEY5002", missingRuntime.Err);
            var unknownOption = Cli("build", "--bogus");
            Assert.Equal(2, unknownOption.ExitCode);
            Assert.Contains("VEY5003", unknownOption.Err);
            var invalidSelfContained = Cli("publish", "--self-contained=maybe");
            Assert.Equal(2, invalidSelfContained.ExitCode);
            Assert.Contains("VEY5443", invalidSelfContained.Err);
            var conflicting = Cli("publish", "--runtime", SdkBuild.CurrentHostRuntime(), "--self-contained", "--framework-dependent");
            Assert.NotEqual(0, conflicting.ExitCode);
            Assert.Contains("VEY5443", conflicting.Err);

            var build = Cli("build");
            Assert.True(build.ExitCode == 0, build.Err);
            var debugHost = SdkBuild.HostExecutablePath(Path.Combine(project, "build", "debug"), "spaceapp");
            var debugRun = RunProcess(debugHost, Array.Empty<string>(), project);
            Assert.True(debugRun.ExitCode == 0, debugRun.Stderr);
            Assert.Equal("Hello, Veyra!", debugRun.Stdout);
            Assert.Equal(0, Cli("run").ExitCode);

            var spacedOut = Path.Combine(root, "out dir with spaces");
            var publish = Cli("publish", "--runtime", SdkBuild.CurrentHostRuntime(), "--framework-dependent", "-o", spacedOut);
            Assert.True(publish.ExitCode == 0, publish.Err + publish.Out);
            var publishedHost = SdkBuild.HostExecutablePath(spacedOut, "spaceapp", SdkBuild.CurrentHostRuntime());
            Assert.True(File.Exists(publishedHost));
            var publishedRun = RunProcess(publishedHost, Array.Empty<string>(), root);
            Assert.True(publishedRun.ExitCode == 0, publishedRun.Stderr);
            Assert.Equal("Hello, Veyra!", publishedRun.Stdout);

            // --self-contained=false is the same as --framework-dependent.
            var fdOut = Path.Combine(root, "fd-out");
            var fd = Cli("publish", "--runtime", SdkBuild.CurrentHostRuntime(), "--self-contained=false", "-o", fdOut);
            Assert.True(fd.ExitCode == 0, fd.Err + fd.Out);
            Assert.Contains("framework-dependent", fd.Out);

            var setup = Cli("setup", "vscode");
            Assert.Equal(0, setup.ExitCode);
            Assert.Contains("code --install-extension", setup.Out);
            Assert.Contains("veyra.veyra-language", File.ReadAllText(Path.Combine(project, ".vscode", "extensions.json")));
        }
        finally
        {
            Directory.SetCurrentDirectory(originalCwd);
            Environment.SetEnvironmentVariable("VEYRA_HOME", originalHome);
            try { Directory.Delete(root, recursive: true); } catch { /* best effort */ }
        }
    }

    [Fact]
    public void VersionMetadataDocsAndZedManifestAreConsistent()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Veyra.sln"))) directory = directory.Parent;
        Assert.NotNull(directory);
        var root = directory!.FullName;
        var version = Veyra.Cli.Program.Version;
        Assert.Equal("1.2.0", version);

        var cliOut = new StringWriter();
        var cliErr = new StringWriter();
        Assert.Equal(0, Veyra.Cli.Program.Run(new[] { "--version" }, cliOut, cliErr));
        Assert.Equal($"veyra {version}", cliOut.ToString().Trim());

        var lspOut = new StringWriter();
        var lspErr = new StringWriter();
        Assert.Equal(0, Veyra.Cli.Program.Run(new[] { "lsp", "--version" }, lspOut, lspErr));
        Assert.Equal($"Veyra Language Server {version}", lspOut.ToString().Trim());
        var helpOut = new StringWriter();
        Assert.Equal(0, Veyra.Cli.Program.Run(new[] { "lsp", "--help" }, helpOut, new StringWriter()));
        Assert.Contains("veyra lsp", helpOut.ToString());
        var badOut = new StringWriter();
        var badErr = new StringWriter();
        Assert.Equal(2, Veyra.Cli.Program.Run(new[] { "lsp", "--unknown" }, badOut, badErr));
        Assert.Contains("VEY5011", badErr.ToString());

        var packageJson = File.ReadAllText(Path.Combine(root, "editors", "vscode", "package.json"));
        Assert.Contains($"\"version\": \"{version}\"", packageJson);
        var packageLock = File.ReadAllText(Path.Combine(root, "editors", "vscode", "package-lock.json"));
        Assert.Contains($"\"version\": \"{version}\"", packageLock);

        var zedRoot = Path.Combine(root, "editors", "zed");
        var manifest = File.ReadAllText(Path.Combine(zedRoot, "extension.toml"));
        Assert.Contains("id = \"veyra\"", manifest);
        Assert.Contains($"version = \"{version}\"", manifest);
        Assert.Contains("[grammars.veyra]", manifest);
        Assert.Contains("[language_servers.veyra-lsp]", manifest);
        var config = File.ReadAllText(Path.Combine(zedRoot, "languages", "veyra", "config.toml"));
        Assert.Contains("path_suffixes = [\"vey\"]", config);
        Assert.Contains("line_comments", config);
        Assert.Contains("brackets", config);
        var highlights = File.ReadAllText(Path.Combine(zedRoot, "languages", "veyra", "highlights.scm"));
        Assert.Contains("using_directive", highlights);
        Assert.Contains("\"using\"", highlights);
        foreach (var query in new[] { "brackets.scm", "indents.scm", "folds.scm", "outline.scm" })
            Assert.True(File.Exists(Path.Combine(zedRoot, "languages", "veyra", query)), query);
        var grammar = File.ReadAllText(Path.Combine(zedRoot, "tree-sitter-veyra", "grammar.js"));
        Assert.Contains("using_directive", grammar);
        Assert.True(File.Exists(Path.Combine(zedRoot, "tree-sitter-veyra", "src", "parser.c")));
        var lib = File.ReadAllText(Path.Combine(zedRoot, "src", "lib.rs"));
        Assert.Contains("language_server_command", lib);
        Assert.Contains("veyra", lib);
        Assert.Contains("lsp", lib);
        Assert.True(File.Exists(Path.Combine(zedRoot, "README.md")));

        foreach (var doc in new[]
        {
            Path.Combine("docs", "USING.md"),
            Path.Combine("docs", "STANDARD_LIBRARY.md"),
            Path.Combine("docs", "LSP.md"),
            Path.Combine("docs", "ZED.md"),
            Path.Combine("docs", "MIGRATION_1.0_TO_1.1.md"),
            Path.Combine("docs", "releases", $"v{version}.md"),
        })
            Assert.True(File.Exists(Path.Combine(root, doc)), doc);
    }

    [Fact]
    public void ReleasePackagingMetadataAndAutomationAreConsistent()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Veyra.sln"))) directory = directory.Parent;
        Assert.NotNull(directory);
        var root = directory!.FullName;
        var cliVersion = Veyra.Cli.Program.Version;
        Assert.Matches(@"^\d+\.\d+\.\d+$", cliVersion);
        var packageJson = File.ReadAllText(Path.Combine(root, "editors", "vscode", "package.json"));
        Assert.Contains($"\"version\": \"{cliVersion}\"", packageJson);
        var packageLock = File.ReadAllText(Path.Combine(root, "editors", "vscode", "package-lock.json"));
        Assert.Contains($"\"version\": \"{cliVersion}\"", packageLock);
        var cliProgram = File.ReadAllText(Path.Combine(root, "src", "Veyra.Cli", "Program.cs"));
        Assert.Contains("Veyra Language Server {Version}", cliProgram);
        var lspServer = File.ReadAllText(Path.Combine(root, "src", "Veyra.Cli", "LanguageServer", "LspServer.cs"));
        Assert.Contains("Veyra.Cli.Program.Version", lspServer);
        var lspProgram = File.ReadAllText(Path.Combine(root, "src", "Veyra.LanguageServer", "Program.cs"));
        Assert.Contains("Veyra.Cli.Program.CommandLsp", lspProgram);
        var zedManifest = File.ReadAllText(Path.Combine(root, "editors", "zed", "extension.toml"));
        Assert.Contains($"version = \"{cliVersion}\"", zedManifest);
        Assert.Contains("editors/zed/tree-sitter-veyra", zedManifest);

        var extension = File.ReadAllText(Path.Combine(root, "editors", "vscode", "src", "extension.ts"));
        Assert.Contains("server", extension);
        Assert.Contains("veyra-lsp", extension);
        Assert.Contains("veyra.dll", extension);
        Assert.Contains("--list-runtimes", extension);
        Assert.Contains("REQUIRED_DOTNET_MAJOR", extension);
        Assert.Contains("veyra.dotnet.path", extension);
        Assert.Contains("fileEvents", extension);
        Assert.Contains("obj/project.assets.json", extension);
        Assert.Contains("extensionVersion", extension);
        Assert.Contains("selectedFile", extension);
        Assert.DoesNotContain("candidateRepoServerDlls", extension);
        Assert.DoesNotContain("addRepoCandidates", extension);
        Assert.Contains("LogStartup", lspServer);
        Assert.Contains("LogWorkspaceStartup", lspServer);
        Assert.Contains("Raylib_cs.dll discovered", lspServer + extension + File.ReadAllText(Path.Combine(root, "src", "Veyra.Cli", "LanguageServer", "VeyraWorkspace.cs")));
        var ignore = File.ReadAllText(Path.Combine(root, "editors", "vscode", ".vscodeignore"));
        var ignoreLines = ignore.Replace("\r\n", "\n").Split('\n').Select(line => line.Trim()).ToArray();
        Assert.DoesNotContain("out/**", ignoreLines);
        Assert.DoesNotContain("out/**/*", ignoreLines);
        Assert.DoesNotContain("server/**", ignoreLines);
        Assert.DoesNotContain("server/**/*.json", ignoreLines);
        var extensionReadme = File.ReadAllText(Path.Combine(root, "editors", "vscode", "README.md"));
        Assert.Contains("code --install-extension", extensionReadme);
        Assert.Contains(cliVersion, extensionReadme);
        Assert.Contains(".NET 10", extensionReadme);
        Assert.True(File.Exists(Path.Combine(root, "editors", "vscode", "LICENSE")));

        var scriptPath = Path.Combine(root, "scripts", "package-release.sh");
        var script = File.ReadAllText(scriptPath);
        foreach (var rid in new[] { "win-x64", "win-arm64", "linux-x64", "linux-arm64", "osx-x64", "osx-arm64" })
            Assert.Contains(rid, script);
        Assert.Contains("SHA256SUMS.txt", script);
        Assert.Contains("vsce package", script);
        Assert.Contains("--self-contained true", script);
        Assert.Contains("--no-self-contained", script);
        Assert.Contains("-p:UseAppHost=false", script);
        Assert.Contains("veyra.deps.json", script);
        Assert.Contains("veyra.runtimeconfig.json", script);
        Assert.Contains("LSP_STAGE", script);
        var workflow = File.ReadAllText(Path.Combine(root, ".github", "workflows", "release.yml"));
        Assert.Contains("tags:", workflow);
        Assert.Contains("v*", workflow);
        Assert.Contains("scripts/package-release.sh", workflow);
        Assert.Contains("gh release create", workflow);
        Assert.Contains("SHA256SUMS.txt", workflow);
        Assert.Contains("veyra-*.zip", workflow);
        Assert.Contains("*.vsix", workflow);
        Assert.True(File.Exists(Path.Combine(root, "docs", "releases", $"v{cliVersion}.md")));
        Assert.True(File.Exists(Path.Combine(root, "docs", "RELEASING.md")));
        if (!OperatingSystem.IsWindows())
        {
            var syntax = RunProcess("bash", new[] { "-n", scriptPath }, root);
            Assert.True(syntax.ExitCode == 0, syntax.Stderr);
        }
    }
}
