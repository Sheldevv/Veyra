using Veyra.Core;
using Veyra.Core.Diagnostics;
using Veyra.Core.Syntax;
using Veyra.Parsing;
using Veyra.Profiles;
using Xunit;

namespace Veyra.Parser.Tests;

public class Veyra121ParserTests
{
    private static ParseResult Parse(string text)
    {
        var profile = new ProfileRegistry().Resolve("Default", new DiagnosticBag())!;
        return ParserFactory.Parse(new SourceText(text, "test.vey"), profile);
    }

    private static void AssertParses(ParseResult result) =>
        Assert.True(!result.HasErrors, string.Join("\n", result.Diagnostics.Select(d => d.Format())));

    [Fact]
    public void ParsesAllRangeFormsInForLoops()
    {
        var result = Parse(
            "fn main() {\n" +
            "    for (a in 0..10) { print(a) }\n" +
            "    for (b in 0...10) { print(b) }\n" +
            "    for (c in 0..=10) { print(c) }\n" +
            "    for (d in 0 until 10) { print(d) }\n" +
            "    for (e in range(10)) { print(e) }\n" +
            "}\n");
        AssertParses(result);
        var loops = Assert.IsType<BlockStatement>(Assert.IsType<FunctionDeclaration>(result.Unit.Declarations[0]).BlockBody)
            .Statements.Cast<ForInStatement>().ToList();
        Assert.Equal(5, loops.Count);
        Assert.IsType<RangeExpression>(loops[0].Iterable);
        Assert.IsType<RangeExpression>(loops[1].Iterable);
        Assert.True(Assert.IsType<RangeExpression>(loops[2].Iterable).Inclusive);
        Assert.True(Assert.IsType<RangeExpression>(loops[3].Iterable).OperatorText == "until");
        Assert.IsType<CallExpression>(loops[4].Iterable);
    }

    [Fact]
    public void ExponentiationIsRightAssociativeAndBindsTighterThanMultiply()
    {
        var result = Parse("a = 2 * 3 ** 2\nb = 2 ** 3 ** 2\nc = -2 ** 2\n");
        AssertParses(result);
        var statements = result.Unit.TopLevelStatements.Cast<VariableDeclarationStatement>().ToList();
        var first = Assert.IsType<BinaryExpression>(statements[0].Initializer);
        Assert.Equal(BinaryOperator.Multiply, first.Operator);
        Assert.IsType<BinaryExpression>(first.Right);
        var second = Assert.IsType<BinaryExpression>(statements[1].Initializer);
        Assert.Equal(BinaryOperator.Power, second.Operator);
        Assert.Equal(BinaryOperator.Power, Assert.IsType<BinaryExpression>(second.Right).Operator);
        var third = Assert.IsType<UnaryExpression>(statements[2].Initializer);
        Assert.Equal(UnaryOperator.Negate, third.Operator);
        Assert.Equal(BinaryOperator.Power, Assert.IsType<BinaryExpression>(third.Operand).Operator);
    }

    [Fact]
    public void ParsesVariadicParametersAndCalls()
    {
        var result = Parse("fn Sum(...values: int) -> int { return 0 }\nfn Sum2(params values: int[]) -> int { return 0 }\nfn Count(...values: decimal) -> int { return values.length }\n");
        AssertParses(result);
        var functions = result.Unit.Declarations.Cast<FunctionDeclaration>().ToList();
        Assert.True(functions[0].Parameters[0].IsVariadic);
        Assert.False(functions[0].Parameters[0].VariadicUsesParams);
        Assert.True(functions[1].Parameters[0].IsVariadic);
        Assert.True(functions[1].Parameters[0].VariadicUsesParams);
        Assert.Equal("decimal", Assert.IsType<NamedTypeNode>(functions[2].Parameters[0].Type).Name);
    }

    [Fact]
    public void ParsesGenericInputAndTypeTokenInput()
    {
        var result = Parse("using std.io\nfn main() {\n    age = input<uint>(\"Age: \")\n    price = input(\"Price: \", decimal)\n    name = input(\"Name: \")\n}\n");
        AssertParses(result);
        var block = Assert.IsType<BlockStatement>(Assert.IsType<FunctionDeclaration>(result.Unit.Declarations[0]).BlockBody);
        var statements = block.Statements.Cast<VariableDeclarationStatement>().Select(d => Assert.IsType<CallExpression>(d.Initializer)).ToList();
        Assert.Equal("uint", Assert.IsType<NamedTypeNode>(statements[0].TypeArguments.Single()).Name);
        Assert.Equal(2, statements[1].Arguments.Count);
        Assert.Equal("decimal", Assert.IsType<IdentifierExpression>(statements[1].Arguments[1]).Name);
        Assert.Empty(statements[2].TypeArguments);
    }

    [Fact]
    public void ParsesDecimalAndNumberTypesAndDecimalLiterals()
    {
        var result = Parse("price: decimal = 19.99m\nvalue: number = 10\n");
        AssertParses(result);
        var statements = result.Unit.TopLevelStatements.Cast<VariableDeclarationStatement>().ToList();
        Assert.Equal("decimal", Assert.IsType<NamedTypeNode>(statements[0].Type).Name);
        Assert.Equal("number", Assert.IsType<NamedTypeNode>(statements[1].Type).Name);
        Assert.Equal(LiteralKind.Decimal, Assert.IsType<LiteralExpression>(statements[0].Initializer).Kind);
    }
}
