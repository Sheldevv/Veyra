using System.Diagnostics;
using Veyra.Cli;
using Veyra.Core.Configuration;
using Xunit;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace Veyra.Integration.Tests;

public class IntegrationTests
{
    private static (int ExitCode, string StdOut, string StdErr) RunProcess(string fileName, IEnumerable<string> args, string workingDirectory, IDictionary<string, string>? environment = null)
    {
        var startInfo = new ProcessStartInfo(fileName)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = workingDirectory,
        };
        foreach (var arg in args) startInfo.ArgumentList.Add(arg);
        if (environment is not null)
        {
            foreach (var pair in environment) startInfo.Environment[pair.Key] = pair.Value;
        }
        using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("Could not start " + fileName);
        var stdout = process.StandardOutput.ReadToEnd();
        var stderr = process.StandardError.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, stdout, stderr);
    }

    private static (int ExitCode, string StdOut, string StdErr) RunVeyraSource(string source, string profile = "Default", IReadOnlyDictionary<string, string>? extraFiles = null,
        string? workingDirectory = null, IDictionary<string, string>? environment = null)
    {
        var directory = Path.Combine(Path.GetTempPath(), "veyra-it-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var sourceFile = Path.Combine(directory, "main.vey");
            File.WriteAllText(sourceFile, source);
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
                ProfileOverride = profile,
                AssemblyName = "ItApp",
                RuntimeAssemblyPath = Path.Combine(AppContext.BaseDirectory, "Veyra.Runtime.dll"),
            });
            if (!result.Success)
            {
                var messages = string.Join("\n", result.Diagnostics.Items.Select(d => d.Format()));
                throw new Xunit.Sdk.XunitException("Compilation failed:\n" + messages);
            }
            var host = DotNetManager.ResolveDotNetHost(directory);
            var run = RunProcess(host, new[] { result.OutputAssemblyPath! }, workingDirectory ?? directory, environment);
            return (run.ExitCode, run.StdOut.Replace("\r\n", "\n"), run.StdErr);
        }
        finally
        {
            try { Directory.Delete(directory, recursive: true); } catch { /* best effort cleanup */ }
        }
    }

    private static string RunOutput(string source, string profile = "Default") 
    {
        var outcome = RunVeyraSource(source, profile);
        Assert.True(outcome.ExitCode == 0, $"Program exited with {outcome.ExitCode}.\nstdout: {outcome.StdOut}\nstderr: {outcome.StdErr}");
        return outcome.StdOut.TrimEnd('\n');
    }

    [Fact]
    public void HelloWorldRunsAndPrintsExpectedOutput()
    {
        var output = RunOutput("fn main() {\n    print(\"Hello, Veyra!\")\n}\n\nmain()");
        Assert.Equal("Hello, Veyra!", output);
    }

    [Fact]
    public void VariablesFunctionsAndInterpolationWork()
    {
        var output = RunOutput(
            "const name: string = \"Sheldi\"\n" +
            "age: uint = 13\n" +
            "inferred = 67\n" +
            "print(`${name} is ${age}, inferred ${inferred}`)\n" +
            "fn greet(who: string) = print(`Hello, ${who}!`)\n" +
            "fn add(a: int, b: int) -> int {\n    return a + b\n}\n" +
            "fn square(x: int) = x * x\n" +
            "greet(\"Veyra\")\nprint(add(2, 3))\nprint(square(4))\nprint(3.14 * 2)");
        Assert.Equal("Sheldi is 13, inferred 67\nHello, Veyra!\n5\n16\n6.28", output);
    }

    [Fact]
    public void ControlFlowLoopsAndSwitchWork()
    {
        var output = RunOutput(
            "fn classify(age: int) -> string {\n" +
            "    if age >= 60 {\n        return \"Senior\"\n    } else if age >= 18 {\n        return \"Adult\"\n    } else {\n        return \"Underage\"\n    }\n}\n" +
            "print(classify(65))\nprint(classify(25))\nprint(classify(10))\n" +
            "enum Direction {\n    North,\n    South,\n    East,\n    West\n}\n" +
            "fn move(dir: Direction) {\n    switch dir {\n        case Direction.North:\n            print(\"up\")\n        case Direction.South:\n            print(\"down\")\n        default:\n            print(\"sideways\")\n    }\n}\n" +
            "move(Direction.North)\nmove(Direction.South)\nmove(Direction.East)\n" +
            "count = 0\nwhile count < 3 {\n    count++\n}\nprint(count)\n" +
            "loop {\n    if count == 5 {\n        break\n    }\n    count++\n}\nprint(count)\n" +
            "total = 0\nfor (n in [1, 2, 3, 4]) {\n    if n == 2 {\n        continue\n    }\n    total += n\n}\nprint(total)");
        Assert.Equal("Senior\nAdult\nUnderage\nup\ndown\nsideways\n3\n5\n8", output);
    }

    [Fact]
    public void ClassesInheritanceAndOverridesWork()
    {
        var output = RunOutput(
            "class Animal(name: string) {\n    health = 100\n    fn speak() { print(`${self.name} makes a sound`) }\n    fn damage(amount: int) { self.health -= amount }\n}\n" +
            "class Dog(name: string) extends Animal(name) {\n    override fn speak() {\n        print(`${self.name} says Woof!`)\n    }\n}\n" +
            "class Cat(name: string) extends Animal(name) {\n    override fn speak() {\n        super.speak()\n        print(\"Actually, meow\")\n    }\n}\n" +
            "dog = Dog(\"Rex\")\ndog.speak()\ndog.damage(30)\nprint(dog.health)\n" +
            "cat = Cat(\"Misty\")\ncat.speak()");
        Assert.Equal("Rex says Woof!\n70\nMisty makes a sound\nActually, meow", output);
    }

    [Fact]
    public void StructsEnumsAndMatchingWork()
    {
        var output = RunOutput(
            "struct Vector2 {\n    x: float\n    y: float\n}\n" +
            "a: Vector2 = Vector2(10, 20)\nb: Vector2 = Vector2(10, 20)\n" +
            "print(a.x + a.y)\nprint(a == b)\n" +
            "enum Status: byte {\n    Pending = 0,\n    Running = 1,\n    Completed = 2\n}\n" +
            "status: Status = Status.Running\nprint(status)\n" +
            "label = match status {\n    Status.Pending => \"waiting\",\n    Status.Running => \"working\",\n    Status.Completed => \"done\"\n}\nprint(label)\n" +
            "match 5 {\n    5 => print(\"five\"),\n    _ => print(\"other\")\n}");
        Assert.Equal("30\ntrue\nRunning\nworking\nfive", output);
    }

    [Fact]
    public void CollectionsAndCollectionApiWork()
    {
        var output = RunOutput(
            "numbers: int[] = [6, 7]\nnumbers.add(10)\nnumbers.insert(0, 100)\nnumbers.remove(7)\nnumbers.removeAt(0)\n" +
            "print(numbers.length)\nprint(numbers[0])\nprint(numbers[1])\nprint(numbers.contains(10))\nprint(numbers.indexOf(10))\n" +
            "numbers[0] = 42\nprint(numbers[0])\n" +
            "holes: dynamic = [6, \"7\"]\nholes.add(\"69\")\nprint(holes.length)\nprint(holes[1])\n" +
            "const settings = {\n    width: 1080,\n    height: 720\n}\nprint(settings[\"width\"])\nprint(settings.height)\nsettings.width = 1920\nprint(settings.width)\n" +
            "unique = {6, 7}\nunique.add(7)\nprint(unique.length)\nprint(unique.contains(6))\n" +
            "fixed: byte[3] = [67, 69, 255]\nprint(fixed[0] + fixed[2])\n" +
            "zeros: int[10]\nprint(zeros.length)\nprint(zeros[3])\n" +
            "empty: int[]\nempty.add(5)\nprint(empty.length)\n" +
            "numbers.clear()\nprint(numbers.length)");
        Assert.Equal("2\n6\n10\ntrue\n1\n42\n3\n7\n1080\n720\n1920\n2\ntrue\n322\n10\n0\n1\n0", output);
    }

    [Fact]
    public void LambdasCallbacksAndClosuresWork()
    {
        var output = RunOutput(
            "numbers: int[] = [1, 2, 3, 4]\n" +
            "doubled = numbers.map((x: int) => x * 2)\nprint(doubled[0])\nprint(doubled[3])\n" +
            "evens = numbers.filter((x: int) => x % 2 == 0)\nprint(evens.length)\n" +
            "total = numbers.reduce(10, (acc: int, x: int) => acc + x)\nprint(total)\n" +
            "print(numbers.any((x: int) => x > 3))\nprint(numbers.all((x: int) => x > 0))\n" +
            "scale = 3\nscaled = numbers.map((x: int) => x * scale)\nprint(scaled[2])\n" +
            "numbers.forEach((x: int) => print(x * 10))");
        Assert.Equal("2\n8\n2\n20\ntrue\ntrue\n9\n10\n20\n30\n40", output);
    }

    [Fact]
    public void ExceptionsThrowCatchFinallyAndCustomTypesWork()
    {
        var output = RunOutput(
            "class ValidationError(msg: string) extends Error(msg) {\n}\n" +
            "fn fail() {\n    throw new ValidationError(\"bad input\")\n}\n" +
            "try {\n    fail()\n} catch (ValidationError error) {\n    print(\"caught: \" + error.message)\n} finally {\n    print(\"Finished\")\n}\n" +
            "try {\n    throw new Error(\"generic\")\n} catch (Error error) {\n    print(error.message)\n}\n" +
            "fn safe() -> int {\n    try {\n        return 1\n    } finally {\n        print(\"cleanup\")\n    }\n}\nprint(safe())");
        Assert.Equal("caught: bad input\nFinished\ngeneric\ncleanup\n1", output);
    }

    [Fact]
    public void StandardLibraryFunctionsWork()
    {
        var output = RunOutput(
            "import std\n" +
            "print(sqrt(16.0))\nprint(pow(2.0, 10.0))\nprint(abs(-7))\nprint(floor(2.9))\nprint(ceil(2.1))\nprint(round(2.6))\n" +
            "print(min(3, 9))\nprint(max(3, 9))\nprint(parseInt(\"42\") + 1)\nprint(parseFloat(\"2.5\") + 0.5)\nprint(toString(123))\n" +
            "print(\"abc\" + 5)\nprint(true && !false)");
        Assert.Equal("4\n1024\n7\n2\n3\n3\n3\n9\n43\n3\n123\nabc5\ntrue", output);
    }

    [Fact]
    public void DotNetInteropReadsWritesAndCatchesExceptions()
    {
        var output = RunOutput(
            "import System\nimport System.IO\n" +
            "Console.WriteLine(\"from dotnet\")\n" +
            "path = \"it_temp_file.txt\"\n" +
            "File.WriteAllText(path, \"saved by veyra\")\n" +
            "print(File.Exists(path))\n" +
            "print(File.ReadAllText(path))\n" +
            "File.Delete(path)\n" +
            "print(File.Exists(path))\n" +
            "try {\n    File.ReadAllText(\"definitely_missing_it_file.txt\")\n} catch (FileNotFoundException e) {\n    print(\"missing file caught\")\n}");
        Assert.Equal("from dotnet\ntrue\nsaved by veyra\nfalse\nmissing file caught", output);
    }

    [Fact]
    public void NativeCInteropCallsSharedLibraryFunctions()
    {
        if (!OperatingSystem.IsLinux() || !File.Exists("/usr/bin/gcc")) return;
        var directory = Path.Combine(Path.GetTempPath(), "veyra-native-it-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var header = "#ifndef DEMO_H\n#define DEMO_H\nint add_numbers(int a, int b);\ndouble half(double value);\nint string_length(const char *text);\n#endif\n";
            var cSource = "#include <string.h>\nint add_numbers(int a, int b) { return a + b; }\ndouble half(double value) { return value / 2.0; }\nint string_length(const char *text) { return (int)strlen(text); }\n";
            var sourceFile = Path.Combine(directory, "main.vey");
            File.WriteAllText(sourceFile, "import \"demo.h\" @link(\"demo\")\nprint(add_numbers(2, 3))\nprint(half(5.0))\nprint(string_length(\"veyra\"))");
            File.WriteAllText(Path.Combine(directory, "demo.h"), header);
            File.WriteAllText(Path.Combine(directory, "demo.c"), cSource);
            var gcc = RunProcess("/usr/bin/gcc", new[] { "-shared", "-fPIC", "-o", Path.Combine(directory, "libdemo.so"), Path.Combine(directory, "demo.c") }, directory);
            Assert.True(gcc.ExitCode == 0, gcc.StdErr);
            var result = CompilerPipeline.Compile(new PipelineOptions
            {
                SourceFile = sourceFile,
                ProjectDirectory = directory,
                AssemblyName = "NativeIt",
                RuntimeAssemblyPath = Path.Combine(AppContext.BaseDirectory, "Veyra.Runtime.dll"),
            });
            Assert.True(result.Success, string.Join("\n", result.Diagnostics.Items.Select(d => d.Format())));
            var run = RunProcess(DotNetManager.ResolveDotNetHost(directory), new[] { result.OutputAssemblyPath! }, directory,
                new Dictionary<string, string> { ["LD_LIBRARY_PATH"] = directory + ":" + (Environment.GetEnvironmentVariable("LD_LIBRARY_PATH") ?? "") });
            Assert.True(run.ExitCode == 0, run.StdErr);
            Assert.Equal("5\n2.5\n5", run.StdOut.Replace("\r\n", "\n").TrimEnd('\n'));
        }
        finally
        {
            try { Directory.Delete(directory, recursive: true); } catch { /* best effort */ }
        }
    }

    [Fact]
    public void PythonProfileRunsFullProgram()
    {
        var output = RunOutput(
            "import std\n\n" +
            "def add(a: int, b: int) -> int:\n    return a + b\n\n" +
            "def classify(n: int) -> string:\n    if n > 10:\n        return \"big\"\n    elif n > 5:\n        return \"medium\"\n    else:\n        return \"small\"\n\n" +
            "print(add(2, 3))\nprint(classify(7))\nprint(classify(12))\n" +
            "items: int[] = [1, 2, 3]\ntotal = 0\nfor x in items:\n    total += x\nprint(total)\n" +
            "i = 0\nwhile i < 3:\n    i += 1\nprint(i)\n" +
            "flag = True and not False\nprint(flag)\n" +
            "try:\n    raise Error(\"bad\")\nexcept Error as e:\n    print(e.message)\nfinally:\n    print(\"cleanup\")\n",
            "Python");
        Assert.Equal("5\nmedium\nbig\n6\n3\ntrue\nbad\ncleanup", output);
    }

    [Fact]
    public void LuaProfileRunsFullProgram()
    {
        var output = RunOutput(
            "import std\n\n" +
            "function add(a: int, b: int) -> int\n    return a + b\nend\n\n" +
            "function classify(n: int) -> string\n    if n > 10 then\n        return \"big\"\n    elseif n > 5 then\n        return \"medium\"\n    else\n        return \"small\"\n    end\nend\n\n" +
            "print(add(2, 3))\nprint(classify(7))\nprint(classify(12))\n" +
            "total = 0\nfor x in [1, 2, 3] do\n    total += x\nend\nprint(total)\n" +
            "try\n    throw Error(\"bad\")\ncatch Error e\n    print(e.message)\nfinally\n    print(\"cleanup\")\nend\n",
            "Lua");
        Assert.Equal("5\nmedium\nbig\n6\nbad\ncleanup", output);
    }

    [Fact]
    public void UnhandledExceptionProducesNonZeroExitCode()
    {
        var outcome = RunVeyraSource("throw new Error(\"kaboom\")");
        Assert.NotEqual(0, outcome.ExitCode);
        Assert.Contains("kaboom", outcome.StdErr);
    }
}
