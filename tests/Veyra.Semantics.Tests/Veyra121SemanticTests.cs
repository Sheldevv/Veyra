using Veyra.Core;
using Veyra.Core.Diagnostics;
using Veyra.Core.Syntax;
using Veyra.Core.Types;
using Veyra.Parsing;
using Veyra.Profiles;
using Veyra.Semantics;
using Xunit;

namespace Veyra.Semantics.Tests;

public class Veyra121SemanticTests
{
    private static SemanticModel Analyze(string source, out DiagnosticBag bag)
    {
        var profile = new ProfileRegistry().Resolve("Default", new DiagnosticBag())!;
        var parse = ParserFactory.Parse(new SourceText(source, "test.vey"), profile);
        bag = new DiagnosticBag();
        bag.AddRange(parse.Diagnostics);
        var runtime = Path.Combine(AppContext.BaseDirectory, "Veyra.Runtime.dll");
        var model = SemanticAnalyzer.Analyze(parse.Unit, bag, new SemanticOptions
        {
            RuntimeAssemblyPath = File.Exists(runtime) ? runtime : null,
        });
        return model;
    }

    private static SemanticModel Analyze(string source)
    {
        var model = Analyze(source, out var bag);
        Assert.True(!bag.HasErrors, string.Join("\n", bag.Items.Select(d => d.Format())));
        return model;
    }

    private static void AssertError(string source, string fragment)
    {
        Analyze(source, out var bag);
        Assert.True(bag.HasErrors, "Expected a diagnostic.");
        Assert.Contains(bag.Items, d => d.Severity == DiagnosticSeverity.Error && d.Message.Contains(fragment, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void TypesDecimalArithmeticPrecisely()
    {
        var model = Analyze("price: decimal = 19.99\ntax: decimal = 0.08\ntotal: decimal = price * (1 + tax)\nneg: decimal = -total\nvalue: number = 5\n");
        var statements = model.Ast.TopLevelStatements.OfType<VariableDeclarationStatement>().ToList();
        Assert.Equal(PrimitiveType.Decimal, model.Declarations[statements[0]].Type);
        Assert.Equal(PrimitiveType.Decimal, model.Declarations[statements[2]].Type);
        Assert.Equal(PrimitiveType.Decimal, model.Declarations[statements[3]].Type);
        Assert.Equal(PrimitiveType.Number, model.Declarations[statements[4]].Type);
    }

    [Fact]
    public void MixedNumericPromotionAndDiagnostics()
    {
        var model = Analyze("a: number = 10\nb: number = 3.14\nr: number = a + b\ns: double = a + 1.5\nn: number = a + 2m\n");
        var declarations = model.Ast.TopLevelStatements.OfType<VariableDeclarationStatement>().ToList();
        Assert.Equal(PrimitiveType.Number, model.Declarations[declarations[2]].Type);
        Assert.Equal(PrimitiveType.Double, model.Declarations[declarations[3]].Type);
        Assert.Equal(PrimitiveType.Number, model.Declarations[declarations[4]].Type);
        AssertError("x: decimal = 1.0 + 2.0m", "cannot be applied");
        AssertError("x = \"a\" ** 2", "requires numeric operands");
    }

    [Fact]
    public void TypesRangesAndRejectsBadEndpointsAndSteps()
    {
        var model = Analyze("fn main() {\n    for (i in 0..10) { print(i) }\n    for (j in 0..=10) { print(j) }\n    for (k in range(10)) { print(k) }\n}\n");
        var block = Assert.IsType<BlockStatement>(Assert.IsType<FunctionDeclaration>(model.Ast.Declarations[0]).BlockBody);
        var loops = block.Statements.OfType<ForInStatement>().ToList();
        foreach (var loop in loops)
        {
            var info = model.Iterations[loop];
            Assert.Equal(IterationKind.Range, info.Kind);
            Assert.Equal(PrimitiveType.Long, info.ElementType);
        }
        AssertError("fn main() { for (i in 0.5..10) { print(i) } }", "Range start must be an integer");
        AssertError("fn main() { for (i in range(0, 10, 0)) { print(i) } }", "step cannot be zero");
        AssertError("fn main() { for (i in range(0.0, 10)) { print(i) } }", "arguments must be integers");
    }

    [Fact]
    public void TypesExponentiationWithRightAssociativityAndDecimalSupport()
    {
        var model = Analyze("a = 2 ** 3\nb = 2.5 ** 3\nc = decimal(2) ** 10\nd = number(2) ** 3\n");
        var statements = model.Ast.TopLevelStatements.OfType<VariableDeclarationStatement>().ToList();
        Assert.Equal(PrimitiveType.Number, model.Declarations[statements[0]].Type);
        Assert.Equal(PrimitiveType.Double, model.Declarations[statements[1]].Type);
        Assert.Equal(PrimitiveType.Decimal, model.Declarations[statements[2]].Type);
        Assert.Equal(PrimitiveType.Number, model.Declarations[statements[3]].Type);
    }

    [Fact]
    public void ResolvesVariadicCallsDirectListsAndOverloads()
    {
        var model = Analyze(
            "fn Sum(...values: int) -> int { return values.length }\n" +
            "fn Words(params values: string[]) -> int { return values.length }\n" +
            "fn Fixed(a: int) -> int { return a }\n" +
            "fn Fixed(...values: int) -> int { return values.length }\n" +
            "fn main() {\n" +
            "    arr: int[] = [1, 2]\n" +
            "    print(Sum())\n" +
            "    print(Sum(1, 2, 3))\n" +
            "    print(Sum(arr))\n" +
            "    print(Words(\"a\", \"b\"))\n" +
            "    print(Fixed(5))\n" +
            "}\n");
        var block = Assert.IsType<BlockStatement>(Assert.IsType<FunctionDeclaration>(model.Ast.Declarations[4]).BlockBody);
        var calls = block.Statements.OfType<ExpressionStatement>()
            .Select(s => Assert.IsType<CallExpression>(Assert.IsType<CallExpression>(s.Expression).Arguments[0])).ToList();
        Assert.True(model.Calls[calls[0]].IsVariadicCall);
        Assert.Equal(0, model.Calls[calls[0]].VariadicArgumentStart);
        Assert.True(model.Calls[calls[1]].IsVariadicCall);
        Assert.False(model.Calls[calls[1]].VariadicPassesList);
        Assert.True(model.Calls[calls[2]].IsVariadicCall);
        Assert.True(model.Calls[calls[2]].VariadicPassesList);
        Assert.True(model.Calls[calls[3]].IsVariadicCall);
        Assert.False(model.Calls[calls[4]].IsVariadicCall);
        AssertError("fn Bad(...a: int, b: int) {}\n", "must be the last parameter");
        AssertError("fn Bad(...a: int, ...b: int) {}\n", "more than one variadic");
        AssertError("fn Bad(...a: int) {}\nfn Bad(...b: string) {}\nfn main() { Bad() }\n", "ambiguous");
        AssertError("fn Sum(...values: int) -> int { return 0 }\nfn main() { Sum(\"x\") }\n", "No overload");
    }

    [Fact]
    public void ChecksTypedInputFormsAndContextualInference()
    {
        var model = Analyze(
            "using std.io\n" +
            "fn main() {\n" +
            "    name = input(\"Name: \")\n" +
            "    age = input<uint>(\"Age: \")\n" +
            "    price = input(\"Price: \", decimal)\n" +
            "    inferred: uint = input(\"Age2: \")\n" +
            "    enabled = input<bool>(\"Enabled: \")\n" +
            "    amount = input<number>(\"Amount: \")\n" +
            "}\n");
        var block = Assert.IsType<BlockStatement>(Assert.IsType<FunctionDeclaration>(model.Ast.Declarations[0]).BlockBody);
        var declarations = block.Statements.OfType<VariableDeclarationStatement>().ToList();
        Assert.Equal(PrimitiveType.String, model.Declarations[declarations[0]].Type);
        Assert.Equal(PrimitiveType.UInt, model.Declarations[declarations[1]].Type);
        Assert.Equal(PrimitiveType.Decimal, model.Declarations[declarations[2]].Type);
        Assert.Equal(PrimitiveType.UInt, model.Declarations[declarations[3]].Type);
        Assert.Equal(PrimitiveType.Bool, model.Declarations[declarations[4]].Type);
        Assert.Equal(PrimitiveType.Number, model.Declarations[declarations[5]].Type);
        var genericCall = Assert.IsType<CallExpression>(declarations[1].Initializer);
        var tokenCall = Assert.IsType<CallExpression>(declarations[2].Initializer);
        Assert.Equal(CallKind.StdInput, model.Calls[genericCall].Kind);
        Assert.Equal(PrimitiveType.UInt, model.Calls[genericCall].InputType);
        Assert.Equal(PrimitiveType.Decimal, model.Calls[tokenCall].InputType);
        AssertError("using std.io\nfn main() { x = input<Foo>(\"x\") }", "Unknown type");
        AssertError("using std.io\nfn main() { x = input(\"x\", list) }", "Unknown type 'list' passed to input");
        AssertError("using std.io\nfn main() { x = input(\"x\", 5) }", "type token");
        AssertError("using std.io\nfn main() { x = input<void>(\"x\") }", "does not support type");
        AssertError("fn main() { x = input(\"x\") }", "using std.io");
    }
}
