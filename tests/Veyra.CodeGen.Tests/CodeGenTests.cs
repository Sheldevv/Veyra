using Microsoft.CodeAnalysis;
using Veyra.CodeGen;
using Veyra.Core;
using Veyra.Core.Diagnostics;
using Veyra.IR;
using Veyra.Parsing;
using Veyra.Profiles;
using Veyra.Semantics;
using Xunit;

namespace Veyra.CodeGen.Tests;

public class CodeGenTests
{
    private sealed record Generated(string Source, IrModule Module, Veyra.Semantics.SemanticModel Model, DiagnosticBag Diagnostics)
    {
        public bool HasErrors => Diagnostics.HasErrors;
    }

    private static Generated Generate(string source, string profileName = "Default", bool emitEntryPoint = true, string? baseDirectory = null)
    {
        var profile = new ProfileRegistry().Resolve(profileName, new DiagnosticBag())!;
        var parse = ParserFactory.Parse(new SourceText(source, "test.vey"), profile);
        var bag = new DiagnosticBag();
        bag.AddRange(parse.Diagnostics);
        var runtime = RuntimePath();
        var model = SemanticAnalyzer.Analyze(parse.Unit, bag, new SemanticOptions
        {
            RuntimeAssemblyPath = File.Exists(runtime) ? runtime : null,
            BaseDirectory = baseDirectory,
            NativeIncludeDirectories = baseDirectory is null ? Array.Empty<string>() : new[] { baseDirectory },
        });
        if (bag.HasErrors)
            throw new Xunit.Sdk.XunitException("Unexpected semantic errors:\n" + string.Join("\n", bag.Items.Select(d => d.Format())));
        var module = IrBuilder.Lower(parse.Unit, model, "TestApp", emitEntryPoint);
        var generated = new CSharpCodeGenerator().Generate(module);
        return new Generated(generated, module, model, bag);
    }

    private static string RuntimePath() => Path.Combine(AppContext.BaseDirectory, "Veyra.Runtime.dll");

    [Fact]
    public void EmitsReadableProgramStructureForClassesAndMethods()
    {
        var generated = Generate(
            "class Animal(name: string) {\n    health = 100\n    fn speak() { print(self.name) }\n    fn damage(amount: int) { self.health -= amount }\n}\n" +
            "class Dog(name: string) extends Animal(name) {\n    override fn speak() { print(\"Woof!\") }\n}\n" +
            "dog = Dog(\"Rex\")\ndog.speak()");
        var source = generated.Source;
        Assert.Contains("internal static class __VeyraProgram", source);
        Assert.Contains("public class Animal", source);
        Assert.Contains("public Animal(string name)", source);
        Assert.Contains("this.name = name;", source);
        Assert.Contains("this.health = 100;", source);
        Assert.Contains("public virtual void speak()", source);
        Assert.Contains("public class Dog : Animal", source);
        Assert.Contains("public Dog(string name) : base(name)", source);
        Assert.Contains("public override void speak()", source);
        Assert.Contains("this.health = ((int)(((int)(this.health)) - (amount)));", source);
    }

    [Fact]
    public void RenamesUserDefinedMainSoGeneratedMainCanExist()
    {
        var generated = Generate("fn Main() {\n    print(\"user main\")\n}\nMain()");
        Assert.Contains("__VeyraUserMain", generated.Source);
        Assert.Contains("static void Main()", generated.Source);
        Assert.DoesNotContain("dynamic", generated.Source);
    }

    [Fact]
    public void MapsCollectionsToDistinctRuntimeTypes()
    {
        var generated = Generate(
            "numbers: int[] = [6, 7]\n" +
            "fixedBytes: byte[3] = [67, 69, 255]\n" +
            "zeros: int[10]\n" +
            "empty: int[]\n" +
            "holes = [6, \"7\"]\n" +
            "unique = {6, 7}\n" +
            "const settings = {\n    width: 1080,\n    height: 720\n}");
        var source = generated.Source;
        Assert.Contains("global::Veyra.Runtime.VeyraList<int> numbers", source);
        Assert.Contains("new global::Veyra.Runtime.VeyraList<int> { 6, 7 }", source);
        Assert.Contains("byte[] fixedBytes", source);
        Assert.Contains("new byte[] { ((byte)(67)), ((byte)(69)), ((byte)(255)) }", source);
        Assert.Contains("new int[10]", source);
        Assert.Contains("VeyraDynamicList", source);
        Assert.Contains("global::Veyra.Runtime.VeyraSet<int> unique", source);
        Assert.Contains("global::Veyra.Runtime.VeyraDict<int> settings", source);
        Assert.DoesNotContain("List<object>", source);
    }

    [Fact]
    public void DefersTopLevelInitializersIntoProgramOrder()
    {
        var generated = Generate(
            "fn say(msg: string) -> int {\n    print(msg)\n    return 1\n}\n" +
            "a = say(\"A\")\nprint(\"B\")\nprint(a)");
        var source = generated.Source;
        Assert.Contains("public static int a;", source);
        var mainIndex = source.IndexOf("static void Main()", StringComparison.Ordinal);
        Assert.True(mainIndex > 0);
        var main = source[mainIndex..];
        var firstInit = main.IndexOf("a = say(\"A\");", StringComparison.Ordinal);
        var secondPrint = main.IndexOf("Print(\"B\")", StringComparison.Ordinal);
        Assert.True(firstInit >= 0 && secondPrint >= 0 && firstInit < secondPrint);
    }

    [Fact]
    public void EmitsMatchAsImmediatelyInvokedFunction()
    {
        var generated = Generate("n = match 1 {\n    1 => 10,\n    _ => 20\n}\nprint(n)");
        Assert.Contains("new global::System.Func<int>(() =>", generated.Source);
        Assert.Contains("var __vy_match0 = 1;", generated.Source);
        Assert.Contains("return 10;", generated.Source);
        Assert.Contains("return 20;", generated.Source);
    }

    [Fact]
    public void EmitsVoidMatchAsActionStatement()
    {
        var generated = Generate("x = 1\nmatch x {\n    1 => print(\"one\"),\n    _ => print(\"other\")\n}");
        Assert.Contains("new global::System.Action(() =>", generated.Source);
        Assert.DoesNotContain("_ = (new global::System.Action", generated.Source);
    }

    [Fact]
    public void EmitsLambdasAsDelegatesAndForInAsForeach()
    {
        var generated = Generate(
            "numbers: int[] = [1, 2, 3]\nplayers = [\"Ann\", \"Bob\"]\n" +
            "doubled = numbers.map((x: int) => x * 2)\n" +
            "for (player in players) {\n    print(player)\n}");
        var source = generated.Source;
        Assert.Contains("new global::System.Func<int, int>((int x) =>", source);
        Assert.Contains(".map<int>(", source);
        Assert.Contains("foreach (var __vy_item", source);
        Assert.Contains("VeyraRuntime.ToEnumerable(players)", source);
        Assert.Contains("string player = ((string)(__vy_item", source);
    }

    [Fact]
    public void EmitsTryCatchFinallyAndThrow()
    {
        var generated = Generate(
            "try {\n    throw new Error(\"boom\")\n} catch (Error e) {\n    print(e.message)\n} finally {\n    print(\"done\")\n}");
        Assert.Contains("throw new global::Veyra.Runtime.VeyraError(\"boom\");", generated.Source);
        Assert.Contains("catch (global::Veyra.Runtime.VeyraError e)", generated.Source);
        Assert.Contains("finally", generated.Source);
        Assert.Contains("Print(e.Message);", generated.Source);
    }

    [Fact]
    public void EmitsStructsAsRecordStructsWithConstructors()
    {
        var generated = Generate("struct Vector2 {\n    x: float\n    y: float\n}\nposition: Vector2 = Vector2(10, 20)\nprint(position.x)");
        Assert.Contains("public record struct Vector2", generated.Source);
        Assert.Contains("public Vector2(float x, float y)", generated.Source);
        Assert.Contains("new Vector2(((float)(10)), ((float)(20)))", generated.Source);
    }

    [Fact]
    public void EmitsDynamicOperationsThroughRuntimeHelpers()
    {
        var generated = Generate("x: dynamic = 5\ny = x + 1\nprint(y)\nlist: dynamic = [1, \"two\"]\nlist[0] = 9\nprint(list.length)");
        Assert.Contains("global::Veyra.Runtime.VeyraRuntime.Add(x, 1)", generated.Source);
        Assert.Contains("global::Veyra.Runtime.VeyraRuntime.SetIndex(list, 0,", generated.Source);
        Assert.Contains("global::Veyra.Runtime.VeyraRuntime.GetLength(list)", generated.Source);
    }

    [Fact]
    public void EmitsNativeImportsWithPInvokeAndCallingConvention()
    {
        var directory = Path.Combine(Path.GetTempPath(), "veyra-cg-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "demo.h"), "int add_numbers(int a, int b);\ndouble half(double value);\nint text_length(const char *text);\n");
            var generated = Generate(
                "import \"demo.h\" @link(\"demo\")\nprint(add_numbers(2, 3))\nprint(text_length(\"abc\"))",
                baseDirectory: directory);
            var source = generated.Source;
            Assert.Contains("public static class Native_demo", source);
            Assert.Contains("[global::System.Runtime.InteropServices.DllImport(\"demo\", EntryPoint = \"add_numbers\", CallingConvention = global::System.Runtime.InteropServices.CallingConvention.Cdecl, ExactSpelling = true)]", source);
            Assert.Contains("public static extern int add_numbers(int a, int b);", source);
            Assert.Contains("public static extern int text_length(string text);", source);
            Assert.Contains("Native_demo.add_numbers(2, 3)", source);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void EmitsStringInterpolationAndFormatting()
    {
        var generated = Generate("name = \"Sheldi\"\nage = 13\nprint(`Hello, ${name}! Age ${age}`)");
        Assert.Contains("VeyraRuntime.FormatValue(name)", generated.Source);
        Assert.Contains("VeyraRuntime.FormatValue(age)", generated.Source);
    }

    [Fact]
    public void EmitsLibraryWithoutEntryPointWhenRequested()
    {
        var generated = Generate("fn triple(x: int) -> int = x * 3", emitEntryPoint: false);
        Assert.DoesNotContain("static void Main()", generated.Source);
        Assert.Contains("public static int triple(int x) =>", generated.Source);
        Assert.Contains("x * 3", generated.Source);
    }

    [Fact]
    public void CompiledGeneratedSourceSucceedsWithRoslyn()
    {
        var generated = Generate(
            "import std\nclass Greeter(name: string) {\n    fn greet() -> string = \"Hello, \" + self.name\n}\n" +
            "g = Greeter(\"Veyra\")\nprint(g.greet())\nprint(add(2, 3))\nfn add(a: int, b: int) -> int { return a + b }\nprint(max(4, 9))");
        var runtime = RuntimePath();
        var service = new CSharpCompilerService();
        var result = service.Compile(generated.Module, new CodeGenOptions
        {
            AssemblyName = "CodeGenCompileTest",
            RuntimeAssemblyPath = runtime,
            EmitExecutable = true,
            Optimization = OptimizationLevel.Debug,
        });
        Assert.True(result.Success, string.Join("\n", result.Errors));
        Assert.NotNull(result.AssemblyBytes);
        Assert.DoesNotContain(" dynamic ", result.Source);
    }
}
