using Veyra.Core;
using Veyra.Core.Diagnostics;
using Veyra.Core.Symbols;
using Veyra.Core.Syntax;
using Veyra.Core.Types;
using Veyra.Parsing;
using Veyra.Profiles;
using Veyra.Semantics;
using Xunit;

namespace Veyra.Semantics.Tests;

public class SemanticTests
{
    private sealed record Analysis(ParseResult Parse, SemanticModel Model, DiagnosticBag Diagnostics)
    {
        public bool HasErrors => Diagnostics.HasErrors;
        public IReadOnlyList<Diagnostic> Errors => Diagnostics.Items.Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
    }

    private static Analysis Analyze(string source, string profileName = "Default", SemanticOptions? options = null)
    {
        var profile = new ProfileRegistry().Resolve(profileName, new DiagnosticBag())!;
        var parse = ParserFactory.Parse(new SourceText(source, "test.vey"), profile);
        var bag = new DiagnosticBag();
        bag.AddRange(parse.Diagnostics);
        var runtime = Path.Combine(AppContext.BaseDirectory, "Veyra.Runtime.dll");
        var effective = options ?? new SemanticOptions
        {
            RuntimeAssemblyPath = File.Exists(runtime) ? runtime : null,
        };
        var model = SemanticAnalyzer.Analyze(parse.Unit, bag, effective);
        return new Analysis(parse, model, bag);
    }

    private static void AssertClean(Analysis analysis) =>
        Assert.True(!analysis.HasErrors, string.Join("\n", analysis.Diagnostics.Items.Select(d => d.Format())));

    private static Diagnostic AssertSingleError(Analysis analysis, string? codePrefix = null)
    {
        var errors = analysis.Errors;
        var error = Assert.Single(errors);
        if (codePrefix is not null) Assert.StartsWith(codePrefix, error.Code);
        return error;
    }

    [Fact]
    public void InfersTypesOfVariablesAndLiterals()
    {
        var analysis = Analyze("x = 5\ny = \"hi\"\nz = 3.14\nb = true\nlist = [1, 2]\nname: string = \"a\"");
        AssertClean(analysis);
        var declarations = analysis.Parse.Unit.TopLevelStatements.OfType<VariableDeclarationStatement>().ToList();
        Assert.Equal(PrimitiveType.Int, analysis.Model.Declarations[declarations[0]].Type);
        Assert.Equal(PrimitiveType.String, analysis.Model.Declarations[declarations[1]].Type);
        Assert.Equal(PrimitiveType.Double, analysis.Model.Declarations[declarations[2]].Type);
        Assert.Equal(PrimitiveType.Bool, analysis.Model.Declarations[declarations[3]].Type);
        var listType = Assert.IsType<ListType>(analysis.Model.Declarations[declarations[4]].Type);
        Assert.Equal(PrimitiveType.Int, listType.ElementType);
        Assert.Equal(PrimitiveType.String, analysis.Model.Declarations[declarations[5]].Type);
    }

    [Fact]
    public void ReportsTypeMismatchWithSourceLocation()
    {
        var analysis = Analyze("x: int = \"oops\"");
        var error = AssertSingleError(analysis, "VEY");
        Assert.Equal("test.vey", error.Span.FilePath);
        Assert.Equal(1, error.Span.Line);
        Assert.Contains("int", error.Message);
    }

    [Fact]
    public void ReportsUndeclaredIdentifier()
    {
        var analysis = Analyze("print(missingName)");
        var error = AssertSingleError(analysis, "VEY");
        Assert.Contains("missingName", error.Message);
    }

    [Fact]
    public void RejectsAssignmentToConstants()
    {
        var analysis = Analyze("const limit = 10\nlimit = 20");
        var error = AssertSingleError(analysis, "VEY");
        Assert.Contains("const", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ResolvesFunctionOverloadsByArgumentTypes()
    {
        var analysis = Analyze(
            "fn combine(a: int, b: int) -> int { return a + b }\n" +
            "fn combine(a: string, b: string) -> string { return a + b }\n" +
            "print(combine(1, 2))\n" +
            "print(combine(\"a\", \"b\"))");
        AssertClean(analysis);
        var calls = analysis.Parse.Unit.TopLevelStatements
            .OfType<ExpressionStatement>()
            .Select(s => ((CallExpression)s.Expression).Arguments[0])
            .Cast<CallExpression>()
            .ToList();
        Assert.Equal(2, calls.Count);
        Assert.Equal(PrimitiveType.Int, analysis.Model.Calls[calls[0]].ResultType);
        Assert.Equal(PrimitiveType.String, analysis.Model.Calls[calls[1]].ResultType);
    }

    [Fact]
    public void ReportsOverloadResolutionFailure()
    {
        var analysis = Analyze("fn combine(a: int, b: int) -> int { return a + b }\nprint(combine(\"a\", \"b\"))");
        var error = AssertSingleError(analysis, "VEY");
        Assert.Contains("combine", error.Message);
    }

    [Fact]
    public void InfersReturnTypesAndChecksDeclaredReturnTypes()
    {
        var inferred = Analyze("fn square(x: int) = x * x\nprint(square(4))");
        AssertClean(inferred);
        var fn = inferred.Model.Functions.Single(f => f.Name == "square");
        Assert.Equal(PrimitiveType.Int, fn.ReturnType);
        var bad = Analyze("fn broken() -> int {\n    return \"nope\"\n}");
        var error = AssertSingleError(bad, "VEY");
        Assert.Equal(2, error.Span.Line);
    }

    [Fact]
    public void ChecksClassInheritanceAndOverrides()
    {
        var valid = Analyze(
            "class Animal(name: string) {\n    fn speak() { print(self.name) }\n}\n" +
            "class Dog(name: string) extends Animal(name) {\n    override fn speak() { print(\"Woof!\") }\n}\n" +
            "dog = Dog(\"Rex\")\ndog.speak()");
        AssertClean(valid);
        var invalid = Analyze(
            "class Animal {\n    fn speak() { print(\"hi\") }\n}\n" +
            "class Dog extends Animal {\n    override fn talk() { print(\"Woof!\") }\n}");
        var error = AssertSingleError(invalid, "VEY");
        Assert.Contains("talk", error.Message);
    }

    [Fact]
    public void ChecksStructConstructionAndValueTypes()
    {
        var valid = Analyze("struct Vector2 {\n    x: float\n    y: float\n}\nposition: Vector2 = Vector2(10, 20)\nprint(position.x + position.y)");
        AssertClean(valid);
        var invalid = Analyze("struct Vector2 {\n    x: float\n    y: float\n}\nposition = Vector2(10)");
        AssertSingleError(invalid, "VEY");
    }

    [Fact]
    public void ChecksEnumsAndSwitch()
    {
        var valid = Analyze(
            "enum Status: byte {\n    Pending = 0,\n    Running = 1,\n    Completed = 2\n}\n" +
            "status: Status = Status.Running\nswitch status {\n    case Status.Pending:\n        print(\"pending\")\n    default:\n        print(\"other\")\n}");
        AssertClean(valid);
        var invalid = Analyze("enum Direction {\n    North,\n    South\n}\ndir = Direction.West");
        var error = AssertSingleError(invalid, "VEY");
        Assert.Contains("West", error.Message);
    }

    [Fact]
    public void DistinguishesListsFixedArraysSetsAndDictionaries()
    {
        var analysis = Analyze(
            "numbers: int[] = [6, 7]\nnumbers.add(10)\nnumbers.insert(0, 100)\nnumbers.remove(7)\nnumbers.removeAt(0)\n" +
            "print(numbers.contains(10))\nprint(numbers.indexOf(10))\nprint(numbers.length)\n" +
            "fixed: byte[3] = [67, 69, 255]\nprint(fixed[2])\n" +
            "zeros: int[10]\nprint(zeros.length)\n" +
            "empty: int[]\nempty.add(5)\n" +
            "unique = {6, 7}\nunique.add(8)\nprint(unique.contains(6))\n" +
            "const settings = {\n    width: 1080,\n    height: 720\n}\nprint(settings[\"width\"])\nprint(settings.width)\n" +
            "holes = [6, \"7\"]\nholes.add(\"69\")\nprint(holes.length)");
        AssertClean(analysis);
        var declarations = analysis.Parse.Unit.TopLevelStatements.OfType<VariableDeclarationStatement>().ToList();
        var numbersDecl = declarations.Single(d => d.Name == "numbers");
        var listType = Assert.IsType<ListType>(analysis.Model.Declarations[numbersDecl].Type);
        Assert.Equal(PrimitiveType.Int, listType.ElementType);
        Assert.True(analysis.Model.Declarations[declarations.Single(d => d.Name == "fixed")].Type is FixedArrayType);
        var holesType = Assert.IsType<ListType>(analysis.Model.Declarations[declarations.Single(d => d.Name == "holes")].Type);
        Assert.Equal(PrimitiveType.Dynamic, holesType.ElementType);
        Assert.IsType<SetType>(analysis.Model.Declarations[declarations.Single(d => d.Name == "unique")].Type);
        Assert.IsType<DictType>(analysis.Model.Declarations[declarations.Single(d => d.Name == "settings")].Type);
    }

    [Fact]
    public void ReportsCollectionElementTypeMismatchAndFixedArraySizeMismatch()
    {
        var wrongElement = Analyze("numbers: int[] = [1, 2]\nnumbers.add(\"nope\")");
        AssertSingleError(wrongElement, "VEY");
        var wrongFixed = Analyze("fixed: byte[3] = [1, 2]");
        var error = AssertSingleError(wrongFixed, "VEY3113");
        Assert.Contains("3", error.Message);
    }

    [Fact]
    public void ChecksMatchExhaustivenessAndVoidArms()
    {
        var nonExhaustive = Analyze("enum Status {\n    Ready,\n    Done\n}\ns: Status = Status.Ready\nmatch s {\n    Status.Ready => print(\"ready\")\n}");
        var error = AssertSingleError(nonExhaustive, "VEY3103");
        Assert.Contains("Done", error.Message);
        var exhaustive = Analyze("enum Status {\n    Ready,\n    Done\n}\ns: Status = Status.Ready\nmatch s {\n    Status.Ready => print(\"ready\"),\n    Status.Done => print(\"done\")\n}");
        AssertClean(exhaustive);
        var valueMatch = Analyze("n = match 1 {\n    1 => 10,\n    _ => 20\n}\nprint(n)");
        AssertClean(valueMatch);
        var mixed = Analyze("match 1 {\n    1 => print(\"a\"),\n    _ => 20\n}");
        AssertSingleError(mixed, "VEY3102");
    }

    [Fact]
    public void DynamicMemberAccessIsRestricted()
    {
        var bad = Analyze("d: dynamic = 5\nprint(d.foo)");
        AssertSingleError(bad, "VEY3085");
        var length = Analyze("d: dynamic = [1, \"two\"]\nprint(d.length)\nd.add(3)");
        AssertClean(length);
    }

    [Fact]
    public void StdFunctionsRequireStdImport()
    {
        var missing = Analyze("print(sqrt(4.0))");
        AssertSingleError(missing, "VEY3094");
        var imported = Analyze("import std\nprint(sqrt(4.0))\nprint(max(3, 9))\nprint(toString(42))");
        AssertClean(imported);
    }

    [Fact]
    public void ChecksTryCatchFinallyAndThrow()
    {
        var valid = Analyze("try {\n    throw new Error(\"Something went wrong!\")\n} catch (Error error) {\n    print(error.message)\n} finally {\n    print(\"Finished\")\n}");
        AssertClean(valid);
        var invalid = Analyze("throw \"not an error\"");
        AssertSingleError(invalid, "VEY");
    }

    [Fact]
    public void ChecksLambdaCallbacksAndClosures()
    {
        var valid = Analyze(
            "numbers: int[] = [1, 2, 3]\n" +
            "doubled = numbers.map((x: int) => x * 2)\n" +
            "evens = numbers.filter((x: int) => x % 2 == 0)\n" +
            "total = numbers.reduce(0, (acc: int, x: int) => acc + x)\n" +
            "print(doubled[0])\nprint(evens.length)\nprint(total)\n" +
            "print(numbers.any((x: int) => x > 2))\nprint(numbers.all((x: int) => x > 0))");
        AssertClean(valid);
        var invalid = Analyze("numbers: int[] = [1, 2]\nprint(numbers.filter((x: int) => \"nope\"))");
        AssertSingleError(invalid, "VEY");
    }

    [Fact]
    public void ResolvesNativeHeaderImports()
    {
        var directory = Path.Combine(Path.GetTempPath(), "veyra-sem-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "demo.h"), "#define SCALE 2\nint add_numbers(int a, int b);\ndouble half(double value);\n");
            var runtime = Path.Combine(AppContext.BaseDirectory, "Veyra.Runtime.dll");
            var analysis = Analyze(
                "import \"demo.h\" @link(\"demo\")\nprint(add_numbers(2, 3))\nprint(half(5.0))",
                options: new SemanticOptions
                {
                    RuntimeAssemblyPath = File.Exists(runtime) ? runtime : null,
                    NativeIncludeDirectories = new[] { directory },
                    BaseDirectory = directory,
                });
            AssertClean(analysis);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void ReportsMissingNativeHeader()
    {
        var analysis = Analyze("import \"does_not_exist.h\" @link(\"x\")");
        AssertSingleError(analysis, "VEY");
    }

    [Fact]
    public void AnalyzesLayoutProfileProgram()
    {
        var analysis = Analyze(
            "import std\n\ndef add(a: int, b: int) -> int:\n    return a + b\n\nprint(add(2, 3))\n",
            "Python");
        AssertClean(analysis);
    }

    [Fact]
    public void ReportsWrongArgumentCountAndType()
    {
        var analysis = Analyze("fn add(a: int, b: int) -> int { return a + b }\nadd(1)\nadd(1, 2, 3)\nadd(1, \"x\")");
        Assert.Equal(3, analysis.Errors.Count);
    }
}
