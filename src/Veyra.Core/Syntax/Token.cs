namespace Veyra.Core.Syntax;

public enum TokenKind
{
    EndOfFile,
    Newline,
    Identifier,
    Number,
    String,
    InterpolatedString,
    Char,
    DocComment,

    // Delimiters
    LParen,
    RParen,
    LBrace,
    RBrace,
    LBracket,
    RBracket,

    // Punctuation
    Comma,
    Dot,
    DotDot,
    DotDotEquals, // ..=
    Ellipsis,     // ...
    Colon,
    Semicolon,
    Arrow,        // ->
    FatArrow,     // =>
    At,           // @
    Question,     // ?
    QuestionQuestion, // ??

    // Operators
    Plus,
    Minus,
    Star,
    Power,        // **
    PowerEquals,  // **=
    Slash,
    Percent,
    PlusPlus,
    MinusMinus,
    PlusEquals,
    MinusEquals,
    StarEquals,
    SlashEquals,
    PercentEquals,
    AmpEquals,
    PipeEquals,
    CaretEquals,
    LessLessEquals,
    GreaterGreaterEquals,
    Equals,
    EqualEqual,
    BangEquals,
    Less,
    LessEqual,
    Greater,
    GreaterEqual,
    Bang,
    AmpAmp,
    PipePipe,
    Amp,
    Pipe,
    Caret,
    Tilde,
    LessLess,
    GreaterGreater,

    // Layout tokens (produced by the layout preprocessor for indentation profiles)
    Indent,
    Dedent,

    Unknown,
}

/// <summary>A lexed token. Keywords are identifiers flagged with <see cref="IsKeyword"/>.</summary>
public sealed record Token(TokenKind Kind, string Text, SourceSpan Span, object? Value = null, bool IsKeyword = false)
{
    public int Start => Span.Start;
    public int End => Span.End;

    public bool Is(string text) => Text == text;

    public override string ToString() => $"{Kind} '{Text}'";
}

/// <summary>One piece of an interpolated string: either literal text or the source of an embedded expression.</summary>
public sealed record InterpolatedPart(string? Text, string? ExpressionSource, SourceSpan ExpressionSpan)
{
    public bool IsExpression => ExpressionSource is not null;
}

/// <summary>Value stored on interpolated string tokens.</summary>
public sealed record InterpolatedStringValue(List<InterpolatedPart> Parts);
