using Veyra.Core;
using Veyra.Core.Diagnostics;
using Veyra.Core.Syntax;
using Veyra.Lexing;
using Xunit;

namespace Veyra.Lexer.Tests;

public class Veyra121LexerTests
{
    private static LexResult Lex(string text) => Veyra.Lexing.Lexer.Lex(new SourceText(text, "test.vey"));

    [Fact]
    public void LexesPowerRangeVariadicAndSuffixTokens()
    {
        var result = Lex("x = 2 ** 3 ** 2\na = 0..10\nb = 0...10\nc = 0..=10\np = params\nfn f(...values: decimal)\nprice = 19.99m\ncount = 255u");
        Assert.DoesNotContain(result.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Contains(result.Tokens, t => t.Kind == TokenKind.Power);
        Assert.Contains(result.Tokens, t => t.Kind == TokenKind.DotDot);
        Assert.Contains(result.Tokens, t => t.Kind == TokenKind.Ellipsis);
        Assert.Contains(result.Tokens, t => t.Kind == TokenKind.DotDotEquals);
        var untilResult = Lex("for (i in 0 until 10) {}");
        Assert.Contains(untilResult.Tokens, t => t.Kind == TokenKind.Identifier && t.Text == "until");
        var decimalToken = Assert.Single(result.Tokens, t => t.Text == "19.99m");
        Assert.IsType<decimal>(decimalToken.Value);
        Assert.Equal(19.99m, (decimal)decimalToken.Value!);
        Assert.Contains(result.Tokens, t => t.Kind == TokenKind.Identifier && t.Text == "params");
    }

    [Fact]
    public void ReportsUnknownNumericSuffix()
    {
        var result = Lex("value = 12xyz");
        Assert.Contains(result.Diagnostics, d => d.Code == "VEY1012");
    }
}
