using Veyra.Core;
using Veyra.Core.Diagnostics;
using Veyra.Core.Syntax;

namespace Veyra.Lexing;

public sealed class LexerOptions
{
    /// <summary>When true, produces Indent/Dedent tokens and suppresses newlines inside brackets (layout profiles).</summary>
    public bool LayoutIndentation { get; init; }

    /// <summary>Words that are classified as keywords (default Veyra keywords when null).</summary>
    public IReadOnlySet<string>? Keywords { get; init; }

    public static LexerOptions Default { get; } = new();
}

public sealed class CommentTrivia
{
    public string Text { get; }
    public bool IsDocumentation { get; }
    public bool IsBlock { get; }
    public SourceSpan Span { get; }

    public CommentTrivia(string text, bool isDocumentation, bool isBlock, SourceSpan span)
    {
        Text = text;
        IsDocumentation = isDocumentation;
        IsBlock = isBlock;
        Span = span;
    }
}

public sealed class LexResult
{
    public SourceText Source { get; }
    public List<Token> Tokens { get; }
    public List<CommentTrivia> Comments { get; }
    public List<Diagnostic> Diagnostics { get; }

    public LexResult(SourceText source, List<Token> tokens, List<CommentTrivia> comments, List<Diagnostic> diagnostics)
    {
        Source = source;
        Tokens = tokens;
        Comments = comments;
        Diagnostics = diagnostics;
    }
}

public static class VeyraKeywords
{
    public static readonly IReadOnlySet<string> Default = new HashSet<string>(StringComparer.Ordinal)
    {
        "const", "fn", "return", "if", "else", "while", "for", "in", "loop", "break", "continue",
        "class", "extends", "override", "struct", "enum", "self", "super", "import", "using", "as",
        "switch", "case", "default", "match", "try", "catch", "finally", "throw", "new",
        "true", "false", "null", "public", "private", "internal", "static", "namespace",
    };

    public static bool IsKeyword(string text) => Default.Contains(text);
}
