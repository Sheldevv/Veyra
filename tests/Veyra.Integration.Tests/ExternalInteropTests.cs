using System.Diagnostics;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Veyra.Cli;
using Veyra.Core.Diagnostics;
using Veyra.LanguageServer;
using Xunit;

namespace Veyra.Integration.Tests;

/// <summary>
/// End-to-end tests for external .NET interop: Veyra source → semantics → IR → C# → executable → program output.
/// Each test compiles a small C# fixture assembly with Roslyn and references it like a restored NuGet package.
/// </summary>
public class ExternalInteropTests
{
    private const string FixtureSource = """
        using System;

        namespace VeyraFixture
        {
            public struct CBool
            {
                public bool Value;
                public CBool(bool value) { Value = value; }
                public static implicit operator bool(CBool value) => value.Value;
                public static implicit operator CBool(bool value) => new CBool(value);
                public static implicit operator CBool(long value) => new CBool(value != 0);
                public override string ToString() => Value ? "true" : "false";
            }

            public struct Truthy
            {
                public bool Value;
                public Truthy(bool value) { Value = value; }
                public static bool operator true(Truthy value) => value.Value;
                public static bool operator false(Truthy value) => !value.Value;
            }

            public struct Point
            {
                public float X;
                public float Y;
                public float Sum { get; set; }
                public Point(float x, float y) { X = x; Y = y; Sum = x + y; }
                public float Length() => MathF.Sqrt(X * X + Y * Y);
                public void Scale(float factor) { X *= factor; Y *= factor; }
            }

            public struct Plain
            {
                public int Value;
                public Plain(int value) { Value = value; }
            }

            public enum Mode
            {
                Off = 0,
                On = 1,
                Auto = 2
            }

            public static class Outer
            {
                public struct Inner
                {
                    public int Value;
                    public Inner(int value) { Value = value; }
                }
            }

            public static class Api
            {
                public static int StaticField = 7;
                public static readonly int ReadOnlyStaticField = 9;
                public static int StaticProperty { get; set; } = 11;

                public static bool IsPositive(int value) => value > 0;
                public static CBool IsEven(int value) => new CBool(value % 2 == 0);
                public static Truthy IsTruthy(int value) => new Truthy(value > 0);
                public static bool AcceptsBool(bool value) => value;
                public static CBool AcceptsAndReturnsCBool(bool value) => new CBool(!value);
                public static CBool Invert(CBool value) => new CBool(!value.Value);

                public static string Overloaded(int value) => "int:" + value;
                public static string Overloaded(string value) => "string:" + value;
                public static string Overloaded(int left, int right) => "two:" + (left + right);

                public static Point MakePoint(float x, float y) => new Point(x, y);
                public static float SumPoint(Point point) => point.X + point.Y;
                public static int SumInner(Outer.Inner inner) => inner.Value * 2;
            }
        }
        """;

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

    private static string BuildFixtureAssembly(string directory, string assemblyName = "VeyraFixture")
    {
        var tree = CSharpSyntaxTree.ParseText(FixtureSource);
        var references = new List<MetadataReference>();
        // Prefer the SDK reference assemblies so the fixture also works in SDK-built projects (like a real NuGet package).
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
        foreach (var path in referencePaths)
            references.Add(MetadataReference.CreateFromFile(path));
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

    private static (bool Success, string Output, DiagnosticBag Diagnostics, PipelineResult Result) CompileFixtureProgram(
        string veyraSource, string? fixtureDirectory = null, string? fixtureDll = null)
    {
        var directory = fixtureDirectory ?? NewTempDirectory("veyra-ext-");
        var ownDirectory = fixtureDirectory is null;
        try
        {
            fixtureDll ??= BuildFixtureAssembly(directory);
            var sourceFile = Path.Combine(directory, "main.vey");
            File.WriteAllText(sourceFile, veyraSource);
            var result = CompilerPipeline.Compile(new PipelineOptions
            {
                SourceFile = sourceFile,
                ProjectDirectory = directory,
                ProfileOverride = "Default",
                AssemblyName = "ExtApp",
                ReferencePaths = new[] { fixtureDll },
                RuntimeAssemblyPath = Path.Combine(AppContext.BaseDirectory, "Veyra.Runtime.dll"),
            });
            var output = "";
            if (result.Success)
            {
                var run = RunProcess(DotNetManager.ResolveDotNetHost(directory), new[] { result.OutputAssemblyPath! }, directory);
                Assert.True(run.ExitCode == 0, $"Program exited with {run.ExitCode}.\nstdout: {run.Stdout}\nstderr: {run.Stderr}");
                output = run.Stdout.Replace("\r\n", "\n").TrimEnd('\n');
            }
            return (result.Success, output, result.Diagnostics, result);
        }
        finally
        {
            if (ownDirectory)
            {
                try { Directory.Delete(directory, recursive: true); } catch { /* best effort */ }
            }
        }
    }

    private static (int ExitCode, string Stdout, string Stderr) RunProcess(string fileName, IEnumerable<string> args, string workingDirectory,
        IDictionary<string, string>? environment = null, string? standardInput = null)
    {
        var startInfo = new ProcessStartInfo(fileName)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = standardInput is not null,
            WorkingDirectory = workingDirectory,
        };
        foreach (var arg in args) startInfo.ArgumentList.Add(arg);
        var host = DotNetManager.ResolveDotNetHost(workingDirectory);
        startInfo.Environment["DOTNET_ROOT"] = Path.GetDirectoryName(host);
        if (environment is not null)
            foreach (var pair in environment) startInfo.Environment[pair.Key] = pair.Value;
        using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("Could not start " + fileName);
        if (standardInput is not null)
        {
            process.StandardInput.Write(standardInput);
            process.StandardInput.Close();
        }
        var stdout = process.StandardOutput.ReadToEnd();
        var stderr = process.StandardError.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, stdout, stderr);
    }

    [Fact]
    public void ExternalBooleanMethodsAndBooleanLikeValuesWorkInConditionsAndOperators()
    {
        var source = """
            import VeyraFixture

            print(Api.IsPositive(3))
            print(Api.IsPositive(-1))
            print(Api.IsEven(4))
            print(!Api.IsEven(3))
            if (Api.IsEven(8)) {
                print("even branch")
            }
            count = 1
            while (!Api.IsEven(count)) {
                count += 1
            }
            print(count)

            a = Api.IsEven(2)
            b = Api.IsEven(4)
            print(a && b)
            print(a && !b)
            print(a || false)
            print(!a || b)
            print(a == true)
            print(b == false)
            print(a != false)
            print(a && true)
            print(false || a)

            flag: bool = Api.IsEven(6)
            print(flag)
            accepted = Api.AcceptsBool(a)
            print(accepted)
            print(Api.AcceptsBool(Api.AcceptsAndReturnsCBool(true)))
            print(Api.AcceptsAndReturnsCBool(false))
            print(Api.Invert(true))

            if (Api.IsTruthy(1)) {
                print("truthy")
            }
            if (!Api.IsTruthy(0)) {
                print("falsy")
            }
            """;
        var result = CompileFixtureProgram(source);
        Assert.True(result.Success, string.Join("\n", result.Diagnostics.Items.Select(d => d.Format())));
        Assert.Equal(
            "true\nfalse\ntrue\ntrue\neven branch\n2\ntrue\nfalse\ntrue\ntrue\ntrue\nfalse\ntrue\ntrue\ntrue\ntrue\ntrue\nfalse\ntrue\nfalse\ntruthy\nfalsy",
            result.Output);
    }

    [Fact]
    public void NonBooleanExternalTypesAreNotSilentlyTreatedAsBooleans()
    {
        var directory = NewTempDirectory("veyra-ext-badbool-");
        try
        {
            var fixture = BuildFixtureAssembly(directory);
            var condition = CompileFixtureProgram("import VeyraFixture\np = Plain(1)\nif (p) {\n    print(1)\n}\n", directory, fixture);
            Assert.False(condition.Success);
            Assert.Contains(condition.Diagnostics.Items, d => d.Code == "VEY3004");
            var negation = CompileFixtureProgram("import VeyraFixture\np = Plain(1)\nprint(!p)\n", directory, fixture);
            Assert.False(negation.Success);
            Assert.Contains(negation.Diagnostics.Items, d => d.Code == "VEY3079");
            var logical = CompileFixtureProgram("import VeyraFixture\np = Plain(1)\nprint(p && true)\n", directory, fixture);
            Assert.False(logical.Success);
            Assert.Contains(logical.Diagnostics.Items, d => d.Code == "VEY3080");
        }
        finally
        {
            try { Directory.Delete(directory, recursive: true); } catch { /* best effort */ }
        }
    }

    [Fact]
    public void ExternalStaticFieldsPropertiesAndEnumMembersResolve()
    {
        var source = """
            import VeyraFixture

            print(Api.StaticField)
            Api.StaticField = 21
            print(Api.StaticField)
            print(Api.StaticProperty)
            Api.StaticProperty = 13
            print(Api.StaticProperty)
            print(Api.ReadOnlyStaticField)

            mode: Mode = Mode.Auto
            print(mode)
            if (mode == Mode.Auto) {
                print("auto")
            }
            if (Mode.Off != mode) {
                print("different")
            }
            """;
        var result = CompileFixtureProgram(source);
        Assert.True(result.Success, string.Join("\n", result.Diagnostics.Items.Select(d => d.Format())));
        Assert.Equal("7\n21\n11\n13\n9\nAuto\nauto\ndifferent", result.Output);

        var directory = NewTempDirectory("veyra-ext-badstatic-");
        try
        {
            var fixture = BuildFixtureAssembly(directory);
            var readonlyAssign = CompileFixtureProgram("import VeyraFixture\nApi.ReadOnlyStaticField = 1\n", directory, fixture);
            Assert.False(readonlyAssign.Success);
            Assert.Contains(readonlyAssign.Diagnostics.Items, d => d.Code == "VEY3005");
            var missing = CompileFixtureProgram("import VeyraFixture\nprint(Api.DoesNotExist)\n", directory, fixture);
            Assert.False(missing.Success);
            Assert.Contains(missing.Diagnostics.Items, d => d.Code == "VEY3084");
        }
        finally
        {
            try { Directory.Delete(directory, recursive: true); } catch { /* best effort */ }
        }
    }

    [Fact]
    public void ExternalStructsConstructMutateAndPassToMethods()
    {
        var source = """
            import VeyraFixture

            p = Point(3, 4)
            print(p.Length())
            print(p.X)
            print(p.Y)
            p.X = 6
            p.Y += 2
            print(p.X, p.Y)
            p.Sum = 10
            p.Sum += 5
            print(p.Sum)
            p.Scale(2)
            print(p.X, p.Y)
            print(Api.SumPoint(p))

            q = Api.MakePoint(1, 2)
            print(q.X, q.Y)
            print(Api.SumPoint(q))
            q.Y = 9.0
            print(Api.SumPoint(q))
            """;
        var result = CompileFixtureProgram(source);
        Assert.True(result.Success, string.Join("\n", result.Diagnostics.Items.Select(d => d.Format())));
        Assert.Equal("5\n3\n4\n6 6\n15\n12 12\n24\n1 2\n3\n10", result.Output);
    }

    [Fact]
    public void ExternalOverloadedMethodsAndNestedTypesResolve()
    {
        var source = """
            import VeyraFixture

            print(Api.Overloaded(5))
            print(Api.Overloaded("hey"))
            print(Api.Overloaded(2, 3))
            inner = Outer.Inner(5)
            print(inner.Value)
            print(Api.SumInner(inner))
            """;
        var result = CompileFixtureProgram(source);
        Assert.True(result.Success, string.Join("\n", result.Diagnostics.Items.Select(d => d.Format())));
        Assert.Equal("int:5\nstring:hey\ntwo:5\n5\n10", result.Output);
    }

    [Fact]
    public void GeneratedCSharpForExternalBooleanLikeValuesCompilesWithExplicitConversions()
    {
        var directory = NewTempDirectory("veyra-ext-codegen-");
        try
        {
            var fixture = BuildFixtureAssembly(directory);
            var source = """
                import VeyraFixture

                a = Api.IsEven(2)
                print(a)
                if (Api.IsEven(2) && !Api.IsEven(3)) {
                    print(Api.AcceptsBool(a))
                }
                print(Api.Invert(a))
                """;
            var result = CompileFixtureProgram(source, directory, fixture);
            Assert.True(result.Success, string.Join("\n", result.Diagnostics.Items.Select(d => d.Format())));
            Assert.Equal("true\ntrue\nfalse", result.Output);
            Assert.NotNull(result.Result.GeneratedSource);
            Assert.Contains("((bool)(global::VeyraFixture.Api.IsEven(2)))", result.Result.GeneratedSource);
            Assert.Contains("((bool)(global::VeyraFixture.Api.IsEven(3)))", result.Result.GeneratedSource);

            // The generated C# must also compile directly with the external reference.
            var service = new Veyra.CodeGen.CSharpCompilerService();
            var compiled = service.CompileSource(result.Result.GeneratedSource!, new Veyra.CodeGen.CodeGenOptions
            {
                AssemblyName = "ExtGenerated",
                RuntimeAssemblyPath = Path.Combine(AppContext.BaseDirectory, "Veyra.Runtime.dll"),
                ReferencePaths = new[] { fixture },
            });
            Assert.True(compiled.Success, string.Join("\n", compiled.Errors));
        }
        finally
        {
            try { Directory.Delete(directory, recursive: true); } catch { /* best effort */ }
        }
    }

    [Fact]
    public void PackageNativeAssetsAreCopiedToBuildOutputAndAppRuns()
    {
        var root = NewTempDirectory("veyra-ext-nativepkg-");
        var originalHome = Environment.GetEnvironmentVariable("VEYRA_HOME");
        var originalCwd = Directory.GetCurrentDirectory();
        try
        {
            Environment.SetEnvironmentVariable("VEYRA_HOME", Path.Combine(root, "home"));
            Directory.SetCurrentDirectory(root);
            Assert.Equal(0, Cli("new", "nativepkg").ExitCode);
            var project = Path.Combine(root, "nativepkg");
            Directory.SetCurrentDirectory(project);

            var fixtureDll = BuildFixtureAssembly(root);
            var packageDirectory = Path.Combine(project, "pkgsrc", "Fake.Native", "1.0.0");
            Directory.CreateDirectory(packageDirectory);
            File.Copy(fixtureDll, Path.Combine(packageDirectory, "VeyraFixture.dll"));
            var rid = SdkBuild.CurrentHostRuntime();
            var nativeName = OperatingSystem.IsWindows() ? "fakenative.dll" : OperatingSystem.IsMacOS() ? "libfakenative.dylib" : "libfakenative.so";
            var nativeDirectory = Path.Combine(packageDirectory, "runtimes", rid, "native");
            Directory.CreateDirectory(nativeDirectory);
            File.WriteAllBytes(Path.Combine(nativeDirectory, nativeName), new byte[] { 1, 2, 3 });

            File.AppendAllText(Path.Combine(project, "veyra.toml"), "\n[packages]\nlocal = \"pkgsrc\"\n");
            var add = Cli("add", "Fake.Native@1.0.0");
            Assert.True(add.ExitCode == 0, add.Err);
            var lockJson = File.ReadAllText(Path.Combine(project, "veyra.lock.json"));
            Assert.Contains("nativeAssets", lockJson);
            Assert.Contains(nativeName, lockJson);

            File.WriteAllText(Path.Combine(project, "src", "main.vey"), "import VeyraFixture\nprint(Api.IsPositive(5))\n");
            var build = Cli("build");
            Assert.True(build.ExitCode == 0, build.Err);
            var buildDirectory = Path.Combine(project, "build", "debug");
            Assert.True(File.Exists(Path.Combine(buildDirectory, "VeyraFixture.dll")));
            Assert.True(File.Exists(Path.Combine(buildDirectory, nativeName)), $"Native asset {nativeName} was not copied to build output.");
            var host = Path.Combine(buildDirectory, OperatingSystem.IsWindows() ? "nativepkg.exe" : "nativepkg");
            var run = RunProcess(host, Array.Empty<string>(), project);
            Assert.True(run.ExitCode == 0, run.Stderr);
            Assert.Equal("true", run.Stdout.Replace("\r\n", "\n").Trim());
        }
        finally
        {
            Directory.SetCurrentDirectory(originalCwd);
            Environment.SetEnvironmentVariable("VEYRA_HOME", originalHome);
            try { Directory.Delete(root, recursive: true); } catch { /* best effort */ }
        }
    }

    [Fact]
    public void RealRaylibCsSampleCompilesToExecutable()
    {
        // This test needs the real Raylib-cs 8.1.0 package. It checks compilation and executable output,
        // but does not open a window (a graphical display is not available in most test environments).
        var nupkg = FindRaylibPackage();
        if (nupkg is null) return;

        var root = NewTempDirectory("veyra-raylib-");
        var originalHome = Environment.GetEnvironmentVariable("VEYRA_HOME");
        var originalCwd = Directory.GetCurrentDirectory();
        try
        {
            Environment.SetEnvironmentVariable("VEYRA_HOME", Path.Combine(root, "home"));
            Directory.SetCurrentDirectory(root);
            Assert.Equal(0, Cli("new", "raydemo").ExitCode);
            var project = Path.Combine(root, "raydemo");
            Directory.SetCurrentDirectory(project);
            var sourceDirectory = Path.Combine(root, "nuget-source");
            Directory.CreateDirectory(sourceDirectory);
            File.Copy(nupkg, Path.Combine(sourceDirectory, "Raylib-cs.8.1.0.nupkg"), overwrite: true);
            File.AppendAllText(Path.Combine(project, "veyra.toml"),
                $"\n[packages]\nlocal = \"{sourceDirectory.Replace("\\", "\\\\")}\"\n");
            var add = Cli("add", "Raylib-cs@8.1.0");
            Assert.True(add.ExitCode == 0, add.Err);

            // Color.Lavender does not exist in Raylib-cs 8.1.0 (Color has Violet, Purple, etc.).
            // The sample uses Color.Violet; see README for the API discrepancy.
            File.WriteAllText(Path.Combine(project, "src", "main.vey"), """
                import Raylib_cs
                import System.Numerics

                const screenWidth = 1280
                const screenHeight = 720

                fn main() {
                    Raylib.InitWindow(screenWidth, screenHeight, "Veyra + Raylib-cs")
                    Raylib.SetTargetFPS(60)

                    player = Vector2(640, 360)
                    speed = 300.0

                    while (!Raylib.WindowShouldClose()) {
                        dt = Raylib.GetFrameTime()

                        if (Raylib.IsKeyDown(KeyboardKey.W)) {
                            player.Y -= speed * dt
                        }
                        if (Raylib.IsKeyDown(KeyboardKey.S)) {
                            player.Y += speed * dt
                        }
                        if (Raylib.IsKeyDown(KeyboardKey.A)) {
                            player.X -= speed * dt
                        }
                        if (Raylib.IsKeyDown(KeyboardKey.D)) {
                            player.X += speed * dt
                        }

                        Raylib.BeginDrawing()
                        Raylib.ClearBackground(Color.DarkBlue)

                        Raylib.DrawText("Built with Veyra!", 20, 20, 30, Color.White)
                        Raylib.DrawCircleV(player, 20, Color.Violet)
                        Raylib.DrawFPS(20, 60)

                        Raylib.EndDrawing()
                    }

                    Raylib.CloseWindow()
                }

                main()
                """);

            var check = Cli("check");
            Assert.True(check.ExitCode == 0, check.Err);
            var transpile = Cli("transpile", "-o", "gen");
            Assert.True(transpile.ExitCode == 0, transpile.Err);
            var generated = File.ReadAllText(Path.Combine(project, "gen", "raydemo.cs"));
            Assert.Contains("((bool)(global::Raylib_cs.Raylib.WindowShouldClose()))", generated);
            Assert.Contains("((bool)(global::Raylib_cs.Raylib.IsKeyDown(global::Raylib_cs.KeyboardKey.W)))", generated);
            Assert.Contains("player.Y = ((float)", generated);
            Assert.Contains("global::Raylib_cs.Color.Violet", generated);
            Assert.Contains("new global::System.Numerics.Vector2(((float)(640)), ((float)(360)))", generated);

            var build = Cli("build");
            Assert.True(build.ExitCode == 0, build.Err);
            var buildDirectory = Path.Combine(project, "build", "debug");
            var host = Path.Combine(buildDirectory, OperatingSystem.IsWindows() ? "raydemo.exe" : "raydemo");
            Assert.True(File.Exists(host), "Raylib sample executable was not produced.");
            Assert.True(File.Exists(Path.Combine(buildDirectory, "Raylib-cs.dll")));
            var nativeName = OperatingSystem.IsWindows() ? "raylib.dll" : OperatingSystem.IsMacOS() ? "libraylib.dylib" : "libraylib.so";
            Assert.True(File.Exists(Path.Combine(buildDirectory, nativeName)), $"Native library {nativeName} was not copied to the build output.");
        }
        finally
        {
            Directory.SetCurrentDirectory(originalCwd);
            Environment.SetEnvironmentVariable("VEYRA_HOME", originalHome);
            try { Directory.Delete(root, recursive: true); } catch { /* best effort */ }
        }
    }

    [Fact]
    public void ExactRaylibReproductionUsesProjectAssetsAndHasZeroLspErrors()
    {
        var nupkg = FindRaylibPackage();
        if (nupkg is null) return;

        var root = NewTempDirectory("veyra-raylib-exact-");
        var originalHome = Environment.GetEnvironmentVariable("VEYRA_HOME");
        var originalCwd = Directory.GetCurrentDirectory();
        try
        {
            Environment.SetEnvironmentVariable("VEYRA_HOME", Path.Combine(root, "home"));
            Directory.SetCurrentDirectory(root);
            Assert.Equal(0, Cli("new", "raydemo").ExitCode);
            var project = Path.Combine(root, "raydemo");
            Directory.SetCurrentDirectory(project);
            var sourceDirectory = Path.Combine(root, "nuget-source");
            Directory.CreateDirectory(sourceDirectory);
            File.Copy(nupkg, Path.Combine(sourceDirectory, "Raylib-cs.8.1.0.nupkg"), overwrite: true);
            File.AppendAllText(Path.Combine(project, "veyra.toml"),
                $"\n[packages]\nlocal = \"{sourceDirectory.Replace("\\", "\\\\")}\"\n");
            var add = Cli("add", "Raylib-cs@8.1.0");
            Assert.True(add.ExitCode == 0, add.Err);

            var assetsPath = Path.Combine(project, "obj", "project.assets.json");
            Assert.True(File.Exists(assetsPath), "Restore must generate obj/project.assets.json.");
            var assetsJson = File.ReadAllText(assetsPath);
            Assert.Contains("Raylib-cs/8.1.0", assetsJson);
            Assert.Contains("lib/net10.0/Raylib-cs.dll", assetsJson);

            var path = Path.Combine(project, "src", "main.vey");
            var text = """
                import Raylib_cs
                import System.Numerics
                using System.Numerics
                using Raylib_cs

                const screenWidth = 1280
                const screenHeight = 720

                fn main() {
                    InitWindow(screenWidth, screenHeight, "Veyra + Raylib-cs")
                    SetTargetFPS(60)

                    player = Vector2(640, 360)
                    speed = 300.0

                    while (!WindowShouldClose()) {
                        dt: float = GetFrameTime()

                        if (IsKeyDown(KeyboardKey.W)) {
                            player.Y -= speed * dt
                        }

                        BeginDrawing()
                        ClearBackground(Color.DarkBlue)
                        DrawText("Built with Veyra!", 20, 20, 30, Color.White)
                        DrawCircleV(player, 20, Color(230, 230, 250))
                        DrawFPS(20, 60)
                        EndDrawing()
                    }

                    CloseWindow()
                }
                main()
                """;
            File.WriteAllText(path, text);

            // The compiler and LSP must both consume obj/project.assets.json even without a Veyra lock file.
            File.Delete(Path.Combine(project, "veyra.lock.json"));
            var check = Cli("check");
            Assert.True(check.ExitCode == 0, check.Err);
            var build = Cli("build");
            Assert.True(build.ExitCode == 0, build.Err);
            var buildDirectory = Path.Combine(project, "build", "debug");
            Assert.True(File.Exists(Path.Combine(buildDirectory, "Raylib-cs.dll")));
            var nativeName = OperatingSystem.IsWindows() ? "raylib.dll" : OperatingSystem.IsMacOS() ? "libraylib.dylib" : "libraylib.so";
            Assert.True(File.Exists(Path.Combine(buildDirectory, nativeName)), $"Native library {nativeName} was not copied from project.assets.json.");

            var serverLog = new StringWriter();
            var workspace = new VeyraWorkspace(serverLog);
            workspace.Open(new Uri(path).AbsoluteUri, path, text, 1);
            var features = new LanguageFeatures(workspace);
            var diagnostics = features.DiagnosticsFor(path);
            var errors = diagnostics.Where(d =>
                JsonSerializer.SerializeToNode(d, JsonRpcConnection.JsonOptions)!["severity"]!.GetValue<int>() == 1).ToList();
            Assert.True(errors.Count == 0, "Exact Raylib reproduction produced LSP errors: " +
                string.Join(" | ", errors.Select(d => JsonSerializer.Serialize(d, JsonRpcConnection.JsonOptions))));
            var snapshot = workspace.GetSnapshot(path);
            Assert.DoesNotContain(snapshot.ConfigurationDiagnostics, d => d.Severity == Veyra.Core.Diagnostics.DiagnosticSeverity.Error);
            Assert.Contains(snapshot.DependencyReferences, r => r.EndsWith("Raylib-cs.dll", StringComparison.Ordinal));
            var logText = serverLog.ToString();
            Assert.Contains("target framework: net10.0", logText);
            Assert.Contains("restore status: ok", logText);
            Assert.Contains("resolved project references: 1", logText);
            Assert.Contains("resolved assembly: Raylib-cs.dll", logText);
            Assert.Contains("nuget assets: " + Path.Combine(project, "obj", "project.assets.json") + " (found)", logText);
            Assert.Contains("Raylib_cs.dll discovered: yes", logText);
            Assert.Contains("Raylib_cs discovered: yes", logText);

            int Offset(string value, string needle, int extra = 0)
            {
                var index = value.IndexOf(needle, StringComparison.Ordinal);
                Assert.True(index >= 0, "Needle not found: " + needle);
                return index + extra;
            }
            List<string> Labels(object completion)
            {
                var node = JsonSerializer.SerializeToNode(completion, JsonRpcConnection.JsonOptions)!;
                return node["items"]!.AsArray().Select(i => i!["label"]!.GetValue<string>()).ToList();
            }

            var probePath = Path.Combine(project, "src", "probe.vey");
            var probeText =
                "import Raylib_cs\n" +
                "import System.Numerics\n" +
                "using System.Numerics\n" +
                "using Raylib_cs\n\n" +
                "fn probe() {\n" +
                "    player = Vector2(640, 360)\n" +
                "    Color.\n" +
                "    player.\n" +
                "    Init\n" +
                "    Raylib.\n" +
                "}\n";
            File.WriteAllText(probePath, probeText);
            workspace.Open(new Uri(probePath).AbsoluteUri, probePath, probeText, 2);
            Assert.Contains("White", Labels(features.Complete(probePath, Offset(probeText, "Color.\n", "Color.".Length))));
            Assert.Contains("DarkBlue", Labels(features.Complete(probePath, Offset(probeText, "Color.\n", "Color.".Length))));
            var playerLabels = Labels(features.Complete(probePath, Offset(probeText, "player.\n", "player.".Length)));
            Assert.Contains("X", playerLabels);
            Assert.Contains("Y", playerLabels);
            Assert.Contains("InitWindow", Labels(features.Complete(probePath, Offset(probeText, "Init\n", "Init".Length))));
            Assert.Contains("InitWindow", Labels(features.Complete(probePath, Offset(probeText, "Raylib.\n", "Raylib.".Length))));
            var hover = JsonSerializer.SerializeToNode(features.Hover(path, Offset(text, "InitWindow", 1)), JsonRpcConnection.JsonOptions);
            Assert.Contains("InitWindow", hover!["contents"]!["value"]!.GetValue<string>());
        }
        finally
        {
            Directory.SetCurrentDirectory(originalCwd);
            Environment.SetEnvironmentVariable("VEYRA_HOME", originalHome);
            try { Directory.Delete(root, recursive: true); } catch { /* best effort */ }
        }
    }

    [Fact]
    public void ProjectLocalPackageFolderExactRaylibAppResolvesWithoutGlobalCache()
    {
        var nupkg = FindRaylibPackage();
        if (nupkg is null) return;

        var root = NewTempDirectory("veyra-raylib-local-");
        var originalHome = Environment.GetEnvironmentVariable("VEYRA_HOME");
        var originalNuget = Environment.GetEnvironmentVariable("NUGET_PACKAGES");
        var originalCwd = Directory.GetCurrentDirectory();
        try
        {
            var home = Path.Combine(root, "home");
            var emptyGlobal = Path.Combine(root, "empty-global-packages");
            Environment.SetEnvironmentVariable("VEYRA_HOME", home);
            Environment.SetEnvironmentVariable("NUGET_PACKAGES", emptyGlobal);
            Directory.SetCurrentDirectory(root);
            Assert.Equal(0, Cli("new", "raydemo").ExitCode);
            var project = Path.Combine(root, "raydemo");
            Directory.SetCurrentDirectory(project);
            var sourceDirectory = Path.Combine(root, "nuget-source");
            Directory.CreateDirectory(sourceDirectory);
            File.Copy(nupkg, Path.Combine(sourceDirectory, "Raylib-cs.8.1.0.nupkg"), overwrite: true);

            // Restore once from a local source, then move the extracted packages to a
            // non-default project-local package folder and remove the package source.
            var restoreManifest =
                "[project]\nname = \"MyApp\"\nversion = \"0.1.0\"\nentry = \"src/main.vey\"\n\n" +
                "[dotnet]\ntarget_framework = \"net10.0\"\n\n" +
                "[dependencies]\n\"Raylib-cs\" = \"*\"\n\n" +
                $"[packages]\nlocal = \"{sourceDirectory.Replace("\\", "\\\\")}\"\n";
            File.WriteAllText(Path.Combine(project, "veyra.toml"), restoreManifest);
            var restore = Cli("restore");
            Assert.True(restore.ExitCode == 0, restore.Out + restore.Err);

            var oldPackages = Path.Combine(project, "packages");
            var localPackages = Path.Combine(project, "local-packages");
            Assert.True(Directory.Exists(oldPackages), "Restore must extract packages into the project packages directory.");
            Directory.Move(oldPackages, localPackages);

            var lockFile = PackageManager.LoadLock(project);
            Assert.NotNull(lockFile);
            foreach (var entry in lockFile!.Packages.Values)
            {
                entry.Assemblies = entry.Assemblies
                    .Select(a => a.StartsWith("packages/", StringComparison.Ordinal) ? "local-packages/" + a["packages/".Length..] : a)
                    .ToList();
                entry.NativeAssets = entry.NativeAssets
                    .Select(a => a.StartsWith("packages/", StringComparison.Ordinal) ? "local-packages/" + a["packages/".Length..] : a)
                    .ToList();
            }
            PackageManager.SaveLock(project, lockFile);

            var assetsPath = Path.Combine(project, "obj", "project.assets.json");
            var assets = JsonNode.Parse(File.ReadAllText(assetsPath))!.AsObject();
            assets["packageFolders"] = new JsonObject
            {
                [localPackages + Path.DirectorySeparatorChar] = new JsonObject(),
            };
            File.WriteAllText(assetsPath, assets.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n");

            File.WriteAllText(Path.Combine(project, "veyra.toml"),
                "[project]\nname = \"MyApp\"\nversion = \"0.1.0\"\nentry = \"src/main.vey\"\n\n" +
                "[dotnet]\ntarget_framework = \"net10.0\"\n\n" +
                "[dependencies]\n\"Raylib-cs\" = \"*\"\n");

            var path = Path.Combine(project, "src", "main.vey");
            var text = """
                import Raylib_cs
                import System.Numerics
                using System.Numerics
                using Raylib_cs

                const screenWidth = 1280
                const screenHeight = 720

                fn main() {
                    InitWindow(screenWidth, screenHeight, "Veyra + Raylib-cs")
                    SetTargetFPS(60)

                    player = Vector2(640, 360)
                    speed = 300.0

                    while (!WindowShouldClose()) {
                        dt: float = GetFrameTime()

                        if (IsKeyDown(KeyboardKey.W)) {
                            player.Y -= speed * dt
                        }
                        if (IsKeyDown(KeyboardKey.S)) {
                            player.Y += speed * dt
                        }
                        if (IsKeyDown(KeyboardKey.A)) {
                            player.X -= speed * dt
                        }
                        if (IsKeyDown(KeyboardKey.D)) {
                            player.X += speed * dt
                        }

                        BeginDrawing()
                        ClearBackground(Color.DarkBlue)

                        DrawText("Built with Veyra!", 20, 20, 30, Color.White)
                        DrawCircleV(player, 20, Color(230, 230, 250))
                        DrawFPS(20, 60)

                        EndDrawing()
                    }

                    CloseWindow()
                }
                main()
                """;
            File.WriteAllText(path, text);
            PackageManager.InvalidateCache(project);

            var localRaylibDll = Path.Combine(localPackages, "raylib-cs", "8.1.0", "lib", "net10.0", "Raylib-cs.dll");
            Assert.True(File.Exists(localRaylibDll));
            Assert.False(Directory.Exists(emptyGlobal), "The fixture must not use the global NuGet package cache.");

            var log = new StringWriter();
            var workspace = new VeyraWorkspace(log);
            workspace.Open(new Uri(path).AbsoluteUri, path, text, 1);
            var features = new LanguageFeatures(workspace);

            int Offset(string value, string needle, int extra = 0)
            {
                var index = value.IndexOf(needle, StringComparison.Ordinal);
                Assert.True(index >= 0, "Needle not found: " + needle);
                return index + extra;
            }
            List<string> Labels(object completion)
            {
                var node = JsonSerializer.SerializeToNode(completion, JsonRpcConnection.JsonOptions)!;
                return node["items"]!.AsArray().Select(i => i!["label"]!.GetValue<string>()).ToList();
            }

            var errors = features.DiagnosticsFor(path).Where(d =>
                JsonSerializer.SerializeToNode(d, JsonRpcConnection.JsonOptions)!["severity"]!.GetValue<int>() == 1).ToList();
            Assert.True(errors.Count == 0, "Project-local Raylib reproduction produced LSP errors: " +
                string.Join(" | ", errors.Select(d => JsonSerializer.Serialize(d, JsonRpcConnection.JsonOptions))));
            var snapshot = workspace.GetSnapshot(path);
            Assert.DoesNotContain(snapshot.ConfigurationDiagnostics, d => d.Severity == Veyra.Core.Diagnostics.DiagnosticSeverity.Error);
            Assert.Contains(snapshot.DependencyReferences, r =>
                r.Replace('\\', '/').EndsWith("local-packages/raylib-cs/8.1.0/lib/net10.0/Raylib-cs.dll", StringComparison.Ordinal));

            var logText = log.ToString();
            Assert.Contains("target framework: net10.0", logText);
            Assert.Contains("manifest: " + Path.Combine(project, "veyra.toml") + " (found)", logText);
            Assert.Contains("lock file: " + Path.Combine(project, "veyra.lock.json") + " (found)", logText);
            Assert.Contains("nuget assets: " + assetsPath + " (found)", logText);
            Assert.Contains("package folders: " + localPackages, logText);
            Assert.Contains("assets target: net10.0", logText);
            Assert.Contains("reference source: project.assets.json", logText);
            Assert.Contains("lock assembly: " + localRaylibDll + " (exists)", logText);
            Assert.Contains("assets compile assembly: " + localRaylibDll + " (exists)", logText);
            Assert.Contains("resolved assembly: Raylib-cs.dll -> " + localRaylibDll + " (exists)", logText);
            Assert.Contains("metadata assembly: Raylib-cs.dll loaded=yes -> " + localRaylibDll, logText);
            var namespacesLine = logText.Split('\n').FirstOrDefault(l => l.Contains("metadata namespaces from Raylib-cs.dll:", StringComparison.Ordinal));
            Assert.NotNull(namespacesLine);
            Assert.Contains("Raylib_cs", namespacesLine);
            Assert.Contains("resolved project references: 1", logText);

            var probePath = Path.Combine(project, "src", "probe.vey");
            var probeText =
                "import Raylib_cs\n" +
                "import System.Numerics\n" +
                "using System.Numerics\n" +
                "using Raylib_cs\n\n" +
                "fn probe() {\n" +
                "    player = Vector2(640, 360)\n" +
                "    Col\n" +
                "    Key\n" +
                "    Vec\n" +
                "    Color.\n" +
                "    KeyboardKey.\n" +
                "    player.\n" +
                "    Raylib.\n" +
                "    Init\n" +
                "}\n";
            File.WriteAllText(probePath, probeText);
            workspace.Open(new Uri(probePath).AbsoluteUri, probePath, probeText, 2);

            Assert.Contains("Color", Labels(features.Complete(probePath, Offset(probeText, "    Col\n", "    Col".Length))));
            Assert.Contains("KeyboardKey", Labels(features.Complete(probePath, Offset(probeText, "    Key\n", "    Key".Length))));
            Assert.Contains("Vector2", Labels(features.Complete(probePath, Offset(probeText, "    Vec\n", "    Vec".Length))));
            Assert.Contains("DarkBlue", Labels(features.Complete(probePath, Offset(probeText, "    Color.\n", "    Color.".Length))));
            Assert.Contains("W", Labels(features.Complete(probePath, Offset(probeText, "    KeyboardKey.\n", "    KeyboardKey.".Length))));
            var playerLabels = Labels(features.Complete(probePath, Offset(probeText, "    player.\n", "    player.".Length)));
            Assert.Contains("X", playerLabels);
            Assert.Contains("Y", playerLabels);
            Assert.Contains("InitWindow", Labels(features.Complete(probePath, Offset(probeText, "    Raylib.\n", "    Raylib.".Length))));
            Assert.Contains("InitWindow", Labels(features.Complete(probePath, Offset(probeText, "    Init\n", "    Init".Length))));
            Assert.Contains("Raylib_cs", Labels(features.Complete(probePath, Offset(probeText, "using Raylib_cs", "using ".Length))));
            Assert.Contains("Raylib_cs", Labels(features.Complete(probePath, Offset(probeText, "import Raylib_cs", "import ".Length))));
            var hover = JsonSerializer.SerializeToNode(features.Hover(path, Offset(text, "InitWindow", 1)), JsonRpcConnection.JsonOptions);
            Assert.Contains("InitWindow", hover!["contents"]!["value"]!.GetValue<string>());
        }
        finally
        {
            Directory.SetCurrentDirectory(originalCwd);
            Environment.SetEnvironmentVariable("VEYRA_HOME", originalHome);
            Environment.SetEnvironmentVariable("NUGET_PACKAGES", originalNuget);
            try { Directory.Delete(root, recursive: true); } catch { /* best effort */ }
        }
    }

    [Fact]
    public void UsingImportedNetNamespaceExposesStaticMembersAndAliasesWork()
    {
        var source = """
            using VeyraFixture
            using VeyraFixture as F

            print(IsPositive(3))
            print(IsPositive(-1))
            print(Overloaded(7))
            print(SumPoint(Point(2.0, 3.0)))
            print(F.Api.IsPositive(4))
            print(Api.StaticProperty)
            """;
        var result = CompileFixtureProgram(source);
        Assert.True(result.Success, string.Join("\n", result.Diagnostics.Items.Select(d => d.Format())));
        Assert.Equal("true\nfalse\nint:7\n5\ntrue\n11", result.Output);
    }

    private static string? FindRaylibPackage()
    {
        var candidates = new List<string>();
        var fromEnvironment = Environment.GetEnvironmentVariable("VEYRA_RAYLIB_NUPKG");
        if (!string.IsNullOrWhiteSpace(fromEnvironment)) candidates.Add(fromEnvironment!);
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        candidates.Add(Path.Combine(home, ".nuget", "packages", "raylib-cs", "8.1.0", "raylib-cs.8.1.0.nupkg"));
        candidates.Add(Path.Combine(Path.GetTempPath(), "nuget", "Raylib-cs.8.1.0.nupkg"));
        foreach (var candidate in candidates)
        {
            if (File.Exists(candidate)) return candidate;
        }
        try
        {
            var directory = Path.Combine(Path.GetTempPath(), "veyra-raylib-package");
            Directory.CreateDirectory(directory);
            var target = Path.Combine(directory, "Raylib-cs.8.1.0.nupkg");
            if (File.Exists(target)) return target;
            using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("Veyra-Tests/1.0");
            var bytes = client.GetByteArrayAsync("https://api.nuget.org/v3-flatcontainer/raylib-cs/8.1.0/raylib-cs.8.1.0.nupkg").GetAwaiter().GetResult();
            File.WriteAllBytes(target, bytes);
            return target;
        }
        catch
        {
            return null;
        }
    }
}
