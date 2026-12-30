using Veyra.Core;
using Veyra.Core.Diagnostics;
using Veyra.Core.Syntax;
using Veyra.Lexing;
using Veyra.Profiles;
using Xunit;

namespace Veyra.Lexer.Tests;

public class LexerTests
{
    private static LexResult Lex(string text, LanguageProfile? profile = null)
    {
        var options = profile is null
            ? null
            : new LexerOptions { LayoutIndentation = profile.BlockStyle == BlockStyle.Layout };
        return Veyra.Lexing.Lexer.Lex(new SourceText(text, "test.vey"), options);
    }

    private static List<TokenKind> Kinds(string text, LanguageProfile? profile = null) =>
        Lex(text, profile).Tokens
            .Where(t => t.Kind is not TokenKind.Newline and not TokenKind.EndOfFile and not TokenKind.DocComment)
            .Select(t => t.Kind)
            .ToList();

    [Fact]
    public void LexesNumbersStringsAndIdentifiers()
    {
        var result = Lex("name = \"Sheldi\"\nage: uint = 13\npi = 3.14\nhex = 0xFF\nbig = 1_000");
        Assert.DoesNotContain(result.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var tokens = result.Tokens;
        Assert.Contains(tokens, t => t.Kind == TokenKind.Identifier && t.Text == "name");
        Assert.Contains(tokens, t => t.Kind == TokenKind.String && t.Text.Contains("Sheldi"));
        Assert.Contains(tokens, t => t.Kind == TokenKind.Number && t.Text == "13");
        Assert.Contains(tokens, t => t.Kind == TokenKind.Number && t.Text == "3.14");
        Assert.Contains(tokens, t => t.Kind == TokenKind.Number && t.Text == "0xFF");
        Assert.Contains(tokens, t => t.Kind == TokenKind.Number && t.Text == "1_000");
    }

    [Fact]
    public void LexesInterpolatedStrings()
    {
        var result = Lex("print(`Hello, ${name}!`)");
        Assert.Contains(result.Tokens, t => t.Kind == TokenKind.InterpolatedString);
        Assert.DoesNotContain(result.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void LexesCommentsAsTrivia()
    {
        var result = Lex("// line\n# hash\n/* block */\n/** doc */\nx = 1");
        Assert.DoesNotContain(result.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Contains(result.Comments, c => c.IsDocumentation);
        Assert.Contains(result.Comments, c => c.IsBlock);
        Assert.DoesNotContain(result.Tokens, t => t.Kind == TokenKind.DocComment);
        Assert.Equal("x", result.Tokens.First(t => t.Kind == TokenKind.Identifier).Text);
    }

    [Fact]
    public void LexesOperatorsAndDelimiters()
    {
        var kinds = Kinds("a -> b => c == d != e <= f >= g && h || i += 2 << 3 ?? 4 ++ --");
        Assert.Contains(TokenKind.Arrow, kinds);
        Assert.Contains(TokenKind.FatArrow, kinds);
        Assert.Contains(TokenKind.EqualEqual, kinds);
        Assert.Contains(TokenKind.BangEquals, kinds);
        Assert.Contains(TokenKind.LessEqual, kinds);
        Assert.Contains(TokenKind.GreaterEqual, kinds);
        Assert.Contains(TokenKind.AmpAmp, kinds);
        Assert.Contains(TokenKind.PipePipe, kinds);
        Assert.Contains(TokenKind.PlusEquals, kinds);
        Assert.Contains(TokenKind.LessLess, kinds);
        Assert.Contains(TokenKind.QuestionQuestion, kinds);
        Assert.Contains(TokenKind.PlusPlus, kinds);
        Assert.Contains(TokenKind.MinusMinus, kinds);
    }

    [Fact]
    public void LexesStringsWithEscapesAndChars()
    {
        var result = Lex("s = \"tab\\tnewline\\nquote\\\"end\"\nc = 'a'");
        Assert.DoesNotContain(result.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var str = result.Tokens.First(t => t.Kind == TokenKind.String);
        Assert.Contains("\\t", str.Text);
        Assert.Contains(result.Tokens, t => t.Kind == TokenKind.Char);
    }

    [Fact]
    public void ReportsUnterminatedStringWithLocation()
    {
        var result = Lex("x = \"oops");
        var error = Assert.Single(result.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(1, error.Span.Line);
        Assert.Equal("test.vey", error.Span.FilePath);
    }

    [Fact]
    public void PythonLayoutProducesIndentAndDedentTokens()
    {
        var registry = new ProfileRegistry();
        var python = registry.Resolve("Python", new DiagnosticBag())!;
        var result = Lex("def main():\n    print(\"hi\")\n", python);
        Assert.Contains(result.Tokens, t => t.Kind == TokenKind.Indent);
        Assert.Contains(result.Tokens, t => t.Kind == TokenKind.Dedent);
        Assert.Contains(result.Tokens, t => t.Kind == TokenKind.Identifier && t.Text == "def");
    }

    [Fact]
    public void TracksLineAndColumn()
    {
        var result = Lex("a = 1\nb = 2");
        var b = result.Tokens.First(t => t.Kind == TokenKind.Identifier && t.Text == "b");
        Assert.Equal(2, b.Span.Line);
        Assert.Equal(1, b.Span.Column);
    }

    [Fact]
    public void LexesUnicodeInStringsAndComments()
    {
        var result = Lex("s = \"héllo ✓\"\n// comment ✓");
        Assert.DoesNotContain(result.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Contains(result.Tokens, t => t.Kind == TokenKind.String && t.Text.Contains("héllo"));
    }
}
