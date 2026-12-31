using System.Diagnostics;
using Veyra.Cli;
using Veyra.Core.Diagnostics;
using Xunit;

namespace Veyra.Integration.Tests;

/// <summary>End-to-end tests for Veyra 1.1: using directives and standard library modules.</summary>
public class Veyra11Tests
{
    private static (bool Success, string Output, DiagnosticBag Diagnostics) CompileTemp(string mainSource, IReadOnlyDictionary<string, string>? extraFiles = null)
    {
        var directory = Path.Combine(Path.GetTempPath(), "veyra11-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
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
                AssemblyName = "V11App",
                RuntimeAssemblyPath = Path.Combine(AppContext.BaseDirectory, "Veyra.Runtime.dll"),
            });
            var output = "";
            if (result.Success)
            {
                var host = DotNetManager.ResolveDotNetHost(directory);
                var startInfo = new ProcessStartInfo(host)
                {
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    WorkingDirectory = directory,
                };
                startInfo.ArgumentList.Add(result.OutputAssemblyPath!);
                startInfo.Environment["DOTNET_ROOT"] = Path.GetDirectoryName(host);
                using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("Could not start dotnet.");
                var stdout = process.StandardOutput.ReadToEnd();
                var stderr = process.StandardError.ReadToEnd();
                process.WaitForExit();
                Assert.True(process.ExitCode == 0, $"Program exited with {process.ExitCode}.\nstdout: {stdout}\nstderr: {stderr}");
                output = stdout.Replace("\r\n", "\n").TrimEnd('\n');
            }
            return (result.Success, output, result.Diagnostics);
        }
        finally
        {
            try { Directory.Delete(directory, recursive: true); } catch { /* best effort */ }
        }
    }

    private static DiagnosticBag Diagnostics(string source, IReadOnlyDictionary<string, string>? extra = null) =>
        CompileTemp(source, extra).Diagnostics;

    [Fact]
    public void UsingVeyraNamespacesAliasesAndNestedNamespacesWork()
    {
        var source = """
            namespace Game.Core {
                public fn clampValue(value: int, minimum: int, maximum: int) -> int {
                    if value < minimum { return minimum }
                    if value > maximum { return maximum }
                    return value
                }
                public struct Vec2 {
                    x: int
                    y: int
                }
                namespace Nested {
                    public fn nested() -> string { return "nested" }
                }
            }

            namespace Game.Extras {
                public fn tag() -> string { return "extra" }
            }

            using Game.Core
            using Game.Core.Nested
            using Game.Extras as Extras

            fn main() {
                print(clampValue(15, 0, 10))
                point = Vec2(3, 4)
                print(point.x + point.y)
                print(nested())
                print(Extras.tag())
                print(Game.Core.clampValue(-1, 0, 5))
                print(Game.Core.Nested.nested())
            }

            main()
            """;
        var result = CompileTemp(source);
        Assert.True(result.Success, string.Join("\n", result.Diagnostics.Items.Select(d => d.Format())));
        Assert.Equal("10\n7\nnested\nextra\n0\nnested", result.Output);
    }

    [Fact]
    public void UsingAmbiguousVeyraNamespacesReportsDiagnosticsInsteadOfSilentlyResolving()
    {
        var source = """
            namespace Alpha {
                public fn greet() -> string { return "a" }
            }
            namespace Beta {
                public fn greet() -> string { return "b" }
            }
            using Alpha
            using Beta
            fn main() {
                print(greet())
            }
            main()
            """;
        var result = CompileTemp(source);
        Assert.False(result.Success);
        Assert.Contains(result.Diagnostics.Items, d => d.Code == "VEY3120" && d.Message.Contains("greet"));

        var typeSource = """
            namespace Alpha {
                public struct Box { value: int }
            }
            namespace Beta {
                public struct Box { value: int }
            }
            using Alpha
            using Beta
            fn main() {
                b: Box = Box(1)
                print(b.value)
            }
            main()
            """;
        var typeResult = CompileTemp(typeSource);
        Assert.False(typeResult.Success);
        Assert.Contains(typeResult.Diagnostics.Items, d => d.Code == "VEY3120" && d.Message.Contains("Box"));
    }

    [Fact]
    public void UsingRespectsVisibilityAcrossLocalImports()
    {
        var extra = new Dictionary<string, string>
        {
            ["library.vey"] = """
                namespace Library {
                    public fn visible() -> string { return "visible" }
                    private fn hidden() -> string { return "hidden" }
                }
                """,
        };
        var good = CompileTemp("import \"library.vey\"\nusing Library\nfn main() { print(visible()) }\nmain()\n", extra);
        Assert.True(good.Success, string.Join("\n", good.Diagnostics.Items.Select(d => d.Format())));
        Assert.Equal("visible", good.Output);

        var hidden = CompileTemp("import \"library.vey\"\nusing Library\nfn main() { print(hidden()) }\nmain()\n", extra);
        Assert.False(hidden.Success);
        Assert.Contains(hidden.Diagnostics.Items, d => d.Code == "VEY3006");
    }

    [Fact]
    public void UsingDotNetNamespacesAliasesAndExplicitQualificationWork()
    {
        var source = """
            using System
            using System.IO

            fn main() {
                Console.WriteLine("dotnet")
                WriteLine("unqualified static")
                path = "using_temp.txt"
                File.WriteAllText(path, "saved")
                print(File.Exists(path))
                print(File.ReadAllText(path))
                File.Delete(path)
                print(File.Exists(path))
                print(Math.Sqrt(16.0))
                System.Console.WriteLine("still qualified")
            }

            main()
            """;
        var result = CompileTemp(source);
        Assert.True(result.Success, string.Join("\n", result.Diagnostics.Items.Select(d => d.Format())));
        Assert.Equal("dotnet\nunqualified static\ntrue\nsaved\nfalse\n4\nstill qualified", result.Output);

        var alias = CompileTemp("""
            using System.IO as IO
            using System as S

            fn main() {
                path = "alias_temp.txt"
                IO.File.WriteAllText(path, "alias")
                print(IO.File.Exists(path))
                print(IO.File.ReadAllText(path))
                IO.File.Delete(path)
                S.Console.WriteLine("aliased")
            }

            main()
            """);
        Assert.True(alias.Success, string.Join("\n", alias.Diagnostics.Items.Select(d => d.Format())));
        Assert.Equal("true\nalias\naliased", alias.Output);
    }

    [Fact]
    public void UsingDiagnosticsCoverInvalidNamespacesDuplicateAliasesAndAmbiguousDotNetMembers()
    {
        var invalid = Diagnostics("using No.Such.Namespace\nfn main() {}\nmain()\n");
        Assert.Contains(invalid.Items, d => d.Code == "VEY3121");

        var duplicateAlias = Diagnostics("using System as S\nusing System.IO as S\nfn main() {}\nmain()\n");
        Assert.Contains(duplicateAlias.Items, d => d.Code == "VEY3122");

        var ambiguous = CompileTemp("using System\nfn main() { print(Sqrt(16.0)) }\nmain()\n");
        Assert.False(ambiguous.Success);
        Assert.Contains(ambiguous.Diagnostics.Items, d => d.Code == "VEY3120");

        var qualifiedModuleWithoutImport = Diagnostics("fn main() { print(std.math.sqrt(16.0)) }\nmain()\n");
        Assert.Contains(qualifiedModuleWithoutImport.Items, d => d.Code == "VEY3123");
    }

    [Fact]
    public void UsingStdModulesExposesFunctionsAndConstantsUnqualified()
    {
        var source = """
            using std.math
            using std.text

            fn main() {
                print(clamp(15, 0, 10))
                print(sqrt(9.0))
                print(pi)
                print(trim("  hi  "))
                print(parseInt("42") + 1)
                print(std.math.max(3, 8))
            }

            main()
            """;
        var result = CompileTemp(source);
        Assert.True(result.Success, string.Join("\n", result.Diagnostics.Items.Select(d => d.Format())));
        Assert.Equal("10\n3\n3.141592653589793\nhi\n43\n8", result.Output);
    }

    [Fact]
    public void StandardLibraryModulesCoverIoTextCollectionsMathTimeJsonAndEnv()
    {
        var source = """
            import std.io
            import std.text
            import std.collections
            import std.math
            import std.time
            import std.json
            import std.env
            using std.math as m

            fn main() {
                dir = "std_test_dir"
                io.createDirectory(dir)
                file = io.combine(dir, "data.txt")
                io.writeText(file, "hello\nworld")
                io.appendText(file, "!")
                print(io.readText(file))
                print(io.exists(file), io.isFile(file))
                stream = io.openWrite(io.combine(dir, "stream.txt"))
                stream.write("line1\n")
                stream.close()
                reader = io.openRead(io.combine(dir, "stream.txt"))
                print(reader.readLine())
                print(reader.atEnd)
                reader.close()
                print(io.getFileName("a/b.txt"), io.getExtension("a/b.txt"))
                print(text.trim(" hi "), text.join(text.split("a,b,c", ","), "-"))
                print(text.capitalize("veyra"), text.parseFloat("2.5") + 0.5, text.tryParseInt("x") == null)
                nums = [3, 1, 2, 2]
                print(collections.sort(nums).length, collections.distinct(nums).length)
                sorted = collections.sort([4, 2, 7])
                print(sorted[0], sorted[1], sorted[2])
                groups = collections.concat([1, 2], [3])
                print(groups.length, groups[2])
                first = {1, 2, 3}
                second = {2, 3, 4}
                print(collections.union(first, second).length, collections.intersect(first, second).length, collections.except(first, second).length)
                table = {"a": 10, "b": 20}
                print(collections.hasKey(table, "a"), collections.getOrDefault(table, "z", 99), collections.count(table))
                stack = collections.stack()
                collections.stackPush(stack, 5)
                print(collections.stackIsEmpty(stack), collections.stackPeek(stack), collections.stackPop(stack), collections.stackIsEmpty(stack))
                queue = collections.queue()
                collections.queueEnqueue(queue, "q")
                print(collections.queuePeek(queue), collections.queueDequeue(queue), collections.queueIsEmpty(queue))
                print(m.clamp(12, 0, 5), m.lerp(0.0, 10.0, 0.25), m.abs(-7), m.max(3, 8))
                t = time.ticks()
                time.sleep(1)
                print(time.elapsedMillis(t) >= 0.0)
                print(time.parseMillis("2026-01-01T00:00:00Z") > 0)
                print(time.formatMillis(0, "yyyy-MM-dd") == "1970-01-01")
                jsonText = json.stringify({"name": "Veyra", "count": 2, "ok": true})
                parsed = json.parse(jsonText)
                print(parsed["name"], json.getInt(parsed, "count"))
                print(json.hasKey(parsed, "name"), json.hasKey(parsed, "missing"))
                print(json.getDouble(parsed, "count"), json.getBool(parsed, "ok"))
                try {
                    json.parse("{bad")
                } catch (Error err) {
                    print("bad json caught")
                }
                try {
                    io.readText("definitely_missing_std_file.txt")
                } catch (Error err) {
                    print("missing file caught")
                }
                env.setVariable("VEYRA_TEST_VAR", "ok")
                print(env.getVariable("VEYRA_TEST_VAR"), env.hasVariable("VEYRA_TEST_VAR"))
                env.unsetVariable("VEYRA_TEST_VAR")
                print(env.hasVariable("VEYRA_TEST_VAR"))
                print(env.arguments().length >= 0, env.processId() > 0, env.platform().length > 0)
                print(env.currentDirectory().length > 0)
                print(io.listFiles(dir).length >= 2)
                io.deleteDirectory(dir, true)
                print(io.exists(dir))
            }

            main()
            """;
        var result = CompileTemp(source);
        Assert.True(result.Success, string.Join("\n", result.Diagnostics.Items.Select(d => d.Format())));
        Assert.Equal(
            "hello\nworld!\ntrue true\nline1\ntrue\nb.txt .txt\nhi a-b-c\nVeyra 3 true\n4 3\n2 4 7\n3 3\n4 2 1\ntrue 99 2\nfalse 5 5 true\nq q true\n5 2.5 7 8\ntrue\ntrue\ntrue\nVeyra 2\ntrue false\n2 true\nbad json caught\nmissing file caught\nok true\nfalse\ntrue true true\ntrue\ntrue\nfalse",
            result.Output);
    }

    [Fact]
    public void LegacyImportStdProgramsRemainCompatible()
    {
        var result = CompileTemp("import std\nprint(sqrt(16.0))\nprint(parseInt(\"42\") + 1)\nprint(max(3, 9))\n");
        Assert.True(result.Success, string.Join("\n", result.Diagnostics.Items.Select(d => d.Format())));
        Assert.Equal("4\n43\n9", result.Output);
    }

    [Fact]
    public void ImportedDotNetStructAndClassConstructorsWorkAcrossImportedNamespaces()
    {
        var source = """
            import System
            import System.IO
            import System.Numerics
            import System.Text

            fn main() {
                player = Vector2(640, 360)
                print(player.X, player.Y)
                stamp = DateTime(2024, 5, 6)
                print(stamp.Year, stamp.Month, stamp.Day)
                stream = MemoryStream()
                print(stream.Length)
                builder = StringBuilder("Veyra")
                print(builder.Length)
            }

            main()
            """;
        var result = CompileTemp(source);
        Assert.True(result.Success, string.Join("\n", result.Diagnostics.Items.Select(d => d.Format())));
        Assert.Equal("640 360\n2024 5 6\n0\n5", result.Output);
    }

    [Fact]
    public void FullyQualifiedDotNetConstructorsWorkWithoutImports()
    {
        var source = """
            fn main() {
                vector = System.Numerics.Vector2(1, 2)
                print(vector.X, vector.Y)
                builder = System.Text.StringBuilder("hi")
                print(builder.Length)
                stream = System.IO.MemoryStream()
                print(stream.Length)
            }

            main()
            """;
        var result = CompileTemp(source);
        Assert.True(result.Success, string.Join("\n", result.Diagnostics.Items.Select(d => d.Format())));
        Assert.Equal("1 2\n2\n0", result.Output);
    }
}
