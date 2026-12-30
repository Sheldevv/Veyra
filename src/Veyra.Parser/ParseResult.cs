using Veyra.Core;
using Veyra.Core.Diagnostics;
using Veyra.Core.Syntax;
using Veyra.Lexing;
using Veyra.Profiles;

namespace Veyra.Parsing;

public sealed class ParseResult
{
    public CompilationUnit Unit { get; }
    public IReadOnlyList<Diagnostic> Diagnostics { get; }
    public IReadOnlyList<CommentTrivia> Comments { get; }
    public SourceText Source { get; }

    public bool HasErrors => Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error);

    public ParseResult(CompilationUnit unit, IReadOnlyList<Diagnostic> diagnostics, IReadOnlyList<CommentTrivia> comments, SourceText source)
    {
        Unit = unit;
        Diagnostics = diagnostics;
        Comments = comments;
        Source = source;
    }
}

/// <summary>Selects the parser frontend for a language profile and runs lexing + parsing.</summary>
public static class ParserFactory
{
    public static ParseResult Parse(SourceText source, LanguageProfile? profile = null)
    {
        profile ??= BuiltInProfiles.CreateDefault();
        var lexOptions = new LexerOptions { LayoutIndentation = profile.BlockStyle == BlockStyle.Layout };
        var lex = Lexer.Lex(source, lexOptions);
        var diagnostics = new DiagnosticBag();
        diagnostics.AddRange(lex.Diagnostics);

        ParserBase parser = profile.BlockStyle switch
        {
            BlockStyle.Layout => new LayoutParser(source, profile, lex.Tokens, diagnostics),
            BlockStyle.Keyword => new KeywordParser(source, profile, lex.Tokens, diagnostics),
            _ => new BraceParser(source, profile, lex.Tokens, diagnostics),
        };
        var unit = parser.ParseCompilationUnit();
        return new ParseResult(unit, diagnostics.Items.ToList(), lex.Comments, source);
    }

    public static ParseResult Parse(string text, string filePath = "", LanguageProfile? profile = null) =>
        Parse(new SourceText(text, filePath), profile);
}
