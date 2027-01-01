using System.Text;
using Veyra.Core;
using Veyra.Core.Diagnostics;
using Veyra.Core.Syntax;

namespace Veyra.Lexing;

/// <summary>Hand-written lexer for Veyra source text.</summary>
public sealed class Lexer
{
    private readonly SourceText _source;
    private readonly string _text;
    private readonly LexerOptions _options;
    private readonly IReadOnlySet<string> _keywords;
    private readonly List<Token> _tokens = new();
    private readonly List<CommentTrivia> _comments = new();
    private readonly List<Diagnostic> _diagnostics = new();
    private readonly List<int> _indentStack = new() { 0 };

    private int _pos;
    private int _line = 1;
    private int _col = 1;
    private int _parenDepth;
    private int _braceDepth;
    private bool _atLineStart = true;

    public Lexer(SourceText source, LexerOptions? options = null)
    {
        _source = source;
        _text = source.Text;
        _options = options ?? LexerOptions.Default;
        _keywords = _options.Keywords ?? VeyraKeywords.Default;
    }

    public static LexResult Lex(string text, string filePath = "", LexerOptions? options = null) =>
        new Lexer(new SourceText(text, filePath), options).LexCore();

    public static LexResult Lex(SourceText source, LexerOptions? options = null) =>
        new Lexer(source, options).LexCore();

    public LexResult LexCore()
    {
        while (true)
        {
            if (_atLineStart)
                HandleLineStart();

            if (_pos >= _text.Length)
                break;
            _atLineStart = false;

            var c = _text[_pos];

            if (c == ' ' || c == '\t' || c == '\f')
            {
                Advance();
                continue;
            }

            if (c == '\r' || c == '\n')
            {
                LexNewline();
                continue;
            }

            if (c == '#')
            {
                LexLineComment(1, isDoc: false);
                continue;
            }

            if (c == '/' && Peek(1) == '/')
            {
                if (Peek(2) == '/' && Peek(3) != '/')
                {
                    LexLineComment(3, isDoc: true);
                }
                else
                {
                    LexLineComment(2, isDoc: false);
                }
                continue;
            }

            if (c == '/' && Peek(1) == '*')
            {
                LexBlockComment();
                continue;
            }

            if (IsIdentifierStart(c))
            {
                LexIdentifier();
                continue;
            }

            if (char.IsDigit(c))
            {
                LexNumber();
                continue;
            }

            if (c == '"')
            {
                if (Peek(1) == '"' && Peek(2) == '"')
                    LexMultilineString();
                else
                    LexString();
                continue;
            }

            if (c == '`')
            {
                LexInterpolatedString();
                continue;
            }

            if (c == '\'')
            {
                LexCharLiteral();
                continue;
            }

            LexOperatorOrPunctuation();
        }

        if (_options.LayoutIndentation)
        {
            while (_indentStack.Count > 1)
            {
                _indentStack.RemoveAt(_indentStack.Count - 1);
                Emit(TokenKind.Dedent, "", CurrentSpan(0));
            }
        }

        Emit(TokenKind.EndOfFile, "", CurrentSpan(0));
        return new LexResult(_source, _tokens, _comments, _diagnostics);
    }

    private void HandleLineStart()
    {
        if (_options.LayoutIndentation && _parenDepth == 0 && _braceDepth == 0)
        {
            var probe = _pos;
            var indent = 0;
            while (probe < _text.Length && (_text[probe] == ' ' || _text[probe] == '\t'))
            {
                if (_text[probe] == ' ')
                {
                    indent++;
                }
                else
                {
                    indent += 4 - (indent % 4);
                }
                probe++;
            }

            var next = probe < _text.Length ? _text[probe] : '\0';
            var isBlank = next is '\r' or '\n' or '\0';
            var isCommentOnly = next == '#' || (next == '/' && probe + 1 < _text.Length && _text[probe + 1] == '/');
            if (!isBlank && !isCommentOnly)
            {
                var indentPos = _pos;
                var indentLine = _line;
                var indentCol = _col;
                while (_pos < probe) Advance();

                var current = _indentStack[^1];
                if (indent > current)
                {
                    _indentStack.Add(indent);
                    Emit(TokenKind.Indent, "", new SourceSpan(_source.FilePath, indentPos, probe - indentPos, indentLine, indentCol));
                }
                else if (indent < current)
                {
                    while (_indentStack.Count > 1 && indent < _indentStack[^1])
                    {
                        _indentStack.RemoveAt(_indentStack.Count - 1);
                        Emit(TokenKind.Dedent, "", new SourceSpan(_source.FilePath, _pos, 0, _line, _col));
                    }
                    if (_indentStack[^1] != indent)
                    {
                        Report("VEY1101", $"Inconsistent indentation: expected {_indentStack[^1]} spaces but found {indent}.", new SourceSpan(_source.FilePath, indentPos, Math.Max(1, probe - indentPos), indentLine, indentCol));
                    }
                }
                _atLineStart = false;
                return;
            }
        }

        // No indentation tokens needed on this line.
        if (_options.LayoutIndentation && _parenDepth == 0 && _braceDepth == 0)
        {
            // Consume leading whitespace; comments/blank lines do not change indentation.
            while (_pos < _text.Length && (_text[_pos] == ' ' || _text[_pos] == '\t')) Advance();
        }
        _atLineStart = false;
    }

    private void LexNewline()
    {
        var start = _pos;
        var line = _line;
        var col = _col;
        if (_text[_pos] == '\r' && Peek(1) == '\n')
        {
            // Consume both characters but treat as one newline.
            _pos++;
            _col++;
            Advance();
        }
        else
        {
            Advance();
        }
        _atLineStart = true;
        if (_parenDepth == 0 && (!_options.LayoutIndentation || _braceDepth == 0))
            Emit(TokenKind.Newline, "\n", new SourceSpan(_source.FilePath, start, _pos - start, line, col));
    }

    private void LexLineComment(int prefixLength, bool isDoc)
    {
        var start = _pos;
        var line = _line;
        var col = _col;
        for (var i = 0; i < prefixLength; i++) Advance();
        var contentStart = _pos;
        while (_pos < _text.Length && _text[_pos] != '\n' && _text[_pos] != '\r') Advance();
        var content = _text[contentStart.._pos].Trim();
        var span = new SourceSpan(_source.FilePath, start, _pos - start, line, col);
        _comments.Add(new CommentTrivia(content, isDoc, false, span));
        // The newline itself is handled by the main loop.
    }

    private void LexBlockComment()
    {
        var start = _pos;
        var line = _line;
        var col = _col;
        var isDoc = Peek(2) == '*' && Peek(3) != '/';
        Advance();
        Advance();
        var depth = 1;
        var contentStart = _pos;
        while (_pos < _text.Length && depth > 0)
        {
            if (_text[_pos] == '/' && Peek(1) == '*')
            {
                depth++;
                Advance();
                Advance();
            }
            else if (_text[_pos] == '*' && Peek(1) == '/')
            {
                depth--;
                if (depth == 0) break;
                Advance();
                Advance();
            }
            else
            {
                Advance();
            }
        }
        var contentEnd = _pos;
        if (_pos >= _text.Length)
        {
            var span = new SourceSpan(_source.FilePath, start, _pos - start, line, col);
            Report("VEY1002", "Unterminated block comment.", span);
            _comments.Add(new CommentTrivia(CleanDoc(_text[contentStart..contentEnd]), isDoc, true, span));
            return;
        }
        Advance();
        Advance();
        var raw = _text[contentStart..Math.Max(contentStart, contentEnd - (isDoc ? 1 : 0))];
        var commentSpan = new SourceSpan(_source.FilePath, start, _pos - start, line, col);
        _comments.Add(new CommentTrivia(CleanDoc(raw), isDoc, true, commentSpan));
    }

    private static string CleanDoc(string raw)
    {
        var lines = raw.Replace("\r\n", "\n").Split('\n');
        var cleaned = new List<string>();
        foreach (var line in lines)
        {
            var t = line.Trim();
            if (t.StartsWith('*')) t = t[1..].TrimStart();
            cleaned.Add(t);
        }
        return string.Join("\n", cleaned).Trim();
    }

    private void LexIdentifier()
    {
        var start = _pos;
        var line = _line;
        var col = _col;
        while (_pos < _text.Length && IsIdentifierPart(_text[_pos])) Advance();
        var text = _text[start.._pos];
        var span = new SourceSpan(_source.FilePath, start, _pos - start, line, col);
        var isKeyword = _keywords.Contains(text);
        Emit(TokenKind.Identifier, text, span, null, isKeyword);
    }

    private void LexNumber()
    {
        var start = _pos;
        var line = _line;
        var col = _col;
        var isFloat = false;
        object? value = null;

        if (_text[_pos] == '0' && (Peek(1) is 'x' or 'X' or 'b' or 'B' or 'o' or 'O'))
        {
            var marker = char.ToLowerInvariant(Peek(1));
            Advance();
            Advance();
            var digitsStart = _pos;
            while (_pos < _text.Length && (IsHexDigit(_text[_pos]) || _text[_pos] == '_')) Advance();
            var digits = _text[digitsStart.._pos].Replace("_", "");
            var radixSuffix = ReadNumericSuffix();
            var span = new SourceSpan(_source.FilePath, start, _pos - start, line, col);
            if (digits.Length == 0)
            {
                Report("VEY1010", "Invalid numeric literal: missing digits.", span);
                Emit(TokenKind.Number, _text[start.._pos], span, 0L);
                return;
            }
            if (radixSuffix.Length > 0 && radixSuffix is not ("u" or "l" or "ul" or "lu"))
                Report("VEY1012", $"Numeric suffix '{radixSuffix}' is not valid for an integer literal.", span);
            try
            {
                var radix = marker switch { 'x' => 16, 'b' => 2, _ => 8 };
                var parsed = Convert.ToUInt64(digits, radix);
                if (parsed > long.MaxValue)
                {
                    Report("VEY1011", "Integer literal is too large.", span);
                    value = 0L;
                }
                else
                {
                    value = (long)parsed;
                }
            }
            catch (Exception)
            {
                Report("VEY1010", $"Invalid numeric literal '{_text[start.._pos]}'.", span);
                value = 0L;
            }
            Emit(TokenKind.Number, _text[start.._pos], span, value);
            return;
        }

        while (_pos < _text.Length && (char.IsDigit(_text[_pos]) || _text[_pos] == '_')) Advance();

        if (_pos < _text.Length && _text[_pos] == '.' && char.IsDigit(Peek(1)))
        {
            isFloat = true;
            Advance();
            while (_pos < _text.Length && (char.IsDigit(_text[_pos]) || _text[_pos] == '_')) Advance();
        }

        if (_pos < _text.Length && (_text[_pos] == 'e' || _text[_pos] == 'E'))
        {
            var save = _pos;
            var next = Peek(1);
            if (char.IsDigit(next) || ((next == '+' || next == '-') && char.IsDigit(Peek(2))))
            {
                isFloat = true;
                Advance();
                if (_text[_pos] == '+' || _text[_pos] == '-') Advance();
                while (_pos < _text.Length && (char.IsDigit(_text[_pos]) || _text[_pos] == '_')) Advance();
            }
            else
            {
                _pos = save;
            }
        }

        var suffix = ReadNumericSuffix();
        var raw = _text[start.._pos];
        var bodyEnd = _pos - suffix.Length;
        var rawBody = _text[start..bodyEnd];
        var numberSpan = new SourceSpan(_source.FilePath, start, _pos - start, line, col);
        var clean = rawBody.Replace("_", "");
        if (suffix.Length > 0 && suffix is not ("u" or "l" or "ul" or "lu" or "f" or "d" or "m"))
        {
            Report("VEY1012", $"Unknown numeric suffix '{suffix}'.", numberSpan);
            suffix = "";
        }
        if (suffix == "m")
        {
            if (decimal.TryParse(clean, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var m))
                value = m;
            else
            {
                Report("VEY1010", $"Invalid decimal literal '{raw}'.", numberSpan);
                value = 0m;
            }
        }
        else if (isFloat || suffix is "f" or "d")
        {
            if (double.TryParse(clean, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d))
                value = d;
            else
            {
                Report("VEY1010", $"Invalid floating-point literal '{raw}'.", numberSpan);
                value = 0.0;
            }
        }
        else
        {
            if (long.TryParse(clean, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var l))
                value = l;
            else
            {
                Report("VEY1011", $"Integer literal '{raw}' is too large.", numberSpan);
                value = 0L;
            }
        }

        Emit(TokenKind.Number, raw, numberSpan, value);
    }

    private string ReadNumericSuffix()
    {
        var suffixStart = _pos;
        while (_pos < _text.Length && char.IsLetter(_text[_pos])) Advance();
        return _text[suffixStart.._pos].ToLowerInvariant();
    }

    private void LexString()
    {
        var start = _pos;
        var line = _line;
        var col = _col;
        Advance(); // opening quote
        var sb = new StringBuilder();
        while (true)
        {
            if (_pos >= _text.Length || _text[_pos] == '\n' || _text[_pos] == '\r')
            {
                var span = new SourceSpan(_source.FilePath, start, _pos - start, line, col);
                Report("VEY1020", "Unterminated string literal.", span);
                Emit(TokenKind.String, _text[start.._pos], span, sb.ToString());
                return;
            }
            var c = _text[_pos];
            if (c == '"')
            {
                Advance();
                break;
            }
            if (c == '\\')
            {
                var escape = ReadEscape(start, line, col);
                if (escape is not null) sb.Append(escape);
                continue;
            }
            sb.Append(c);
            Advance();
        }
        var stringSpan = new SourceSpan(_source.FilePath, start, _pos - start, line, col);
        Emit(TokenKind.String, _text[start.._pos], stringSpan, sb.ToString(), rawText: _text[start.._pos]);
    }

    private void LexMultilineString()
    {
        var start = _pos;
        var line = _line;
        var col = _col;
        Advance();
        Advance();
        Advance();
        var sb = new StringBuilder();

        // A newline directly after the opening delimiter is trimmed.
        if (_pos < _text.Length && (_text[_pos] == '\n' || _text[_pos] == '\r'))
        {
            if (_text[_pos] == '\r' && Peek(1) == '\n') Advance();
            Advance();
        }

        var closed = false;
        while (_pos < _text.Length)
        {
            if (_text[_pos] == '"' && Peek(1) == '"' && Peek(2) == '"')
            {
                Advance();
                Advance();
                Advance();
                closed = true;
                break;
            }
            if (_text[_pos] == '\\')
            {
                var escape = ReadEscape(start, line, col);
                if (escape is not null) sb.Append(escape);
                continue;
            }
            sb.Append(_text[_pos]);
            Advance();
        }

        if (!closed)
        {
            var badSpan = new SourceSpan(_source.FilePath, start, _pos - start, line, col);
            Report("VEY1021", "Unterminated multiline string literal.", badSpan);
        }

        var value = DedentMultiline(sb.ToString());
        var span = new SourceSpan(_source.FilePath, start, _pos - start, line, col);
        Emit(TokenKind.String, _text[start.._pos], span, value, rawText: _text[start.._pos]);
    }

    private static string DedentMultiline(string raw)
    {
        var lines = raw.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var minIndent = int.MaxValue;
        foreach (var line in lines)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            var indent = 0;
            while (indent < line.Length && (line[indent] == ' ' || line[indent] == '\t')) indent++;
            if (indent < minIndent) minIndent = indent;
        }
        if (minIndent == int.MaxValue) minIndent = 0;
        for (var i = 0; i < lines.Length; i++)
        {
            lines[i] = lines[i].Length >= minIndent ? lines[i][minIndent..] : "";
        }
        return string.Join("\n", lines);
    }

    private void LexInterpolatedString()
    {
        var start = _pos;
        var line = _line;
        var col = _col;
        Advance(); // opening backtick
        var parts = new List<InterpolatedPart>();
        var sb = new StringBuilder();
        var closed = false;

        void FlushText(SourceSpan span)
        {
            if (sb.Length > 0)
            {
                parts.Add(new InterpolatedPart(sb.ToString(), null, span));
                sb.Clear();
            }
        }

        while (_pos < _text.Length)
        {
            var c = _text[_pos];
            if (c == '`')
            {
                FlushText(new SourceSpan(_source.FilePath, _pos, 0, _line, _col));
                Advance();
                closed = true;
                break;
            }
            if (c == '\\')
            {
                var escape = ReadEscape(start, line, col);
                if (escape is not null) sb.Append(escape);
                continue;
            }
            if (c == '$' && Peek(1) == '{')
            {
                FlushText(new SourceSpan(_source.FilePath, _pos, 0, _line, _col));
                var interpStart = _pos;
                var interpLine = _line;
                var interpCol = _col;
                Advance();
                Advance();
                var exprStart = _pos;
                var exprLine = _line;
                var exprCol = _col;
                var depth = 1;
                while (_pos < _text.Length && depth > 0)
                {
                    var e = _text[_pos];
                    if (e == '{')
                    {
                        depth++;
                        Advance();
                    }
                    else if (e == '}')
                    {
                        depth--;
                        if (depth == 0) break;
                        Advance();
                    }
                    else if (e == '"' || e == '\'')
                    {
                        // Skip a nested ordinary string or char literal.
                        var quote = e;
                        Advance();
                        while (_pos < _text.Length && _text[_pos] != quote && _text[_pos] != '\n')
                        {
                            if (_text[_pos] == '\\') Advance();
                            Advance();
                        }
                        if (_pos < _text.Length && _text[_pos] == quote) Advance();
                    }
                    else
                    {
                        Advance();
                    }
                }
                if (_pos >= _text.Length)
                {
                    Report("VEY1023", "Unterminated interpolation expression.", new SourceSpan(_source.FilePath, interpStart, _pos - interpStart, interpLine, interpCol));
                    parts.Add(new InterpolatedPart(null, _text[exprStart.._pos], new SourceSpan(_source.FilePath, exprStart, _pos - exprStart, exprLine, exprCol)));
                    break;
                }
                var source = _text[exprStart.._pos];
                var exprSpan = new SourceSpan(_source.FilePath, exprStart, _pos - exprStart, exprLine, exprCol);
                if (string.IsNullOrWhiteSpace(source))
                    Report("VEY1024", "Empty interpolation expression.", exprSpan);
                parts.Add(new InterpolatedPart(null, source, exprSpan));
                Advance(); // closing }
                continue;
            }
            if (c == '\n' || c == '\r')
            {
                sb.Append('\n');
                if (c == '\r' && Peek(1) == '\n') Advance();
                Advance();
                continue;
            }
            sb.Append(c);
            Advance();
        }

        if (!closed)
        {
            Report("VEY1022", "Unterminated interpolated string literal.", new SourceSpan(_source.FilePath, start, _pos - start, line, col));
        }

        var span = new SourceSpan(_source.FilePath, start, _pos - start, line, col);
        Emit(TokenKind.InterpolatedString, _text[start.._pos], span, new InterpolatedStringValue(parts), rawText: _text[start.._pos]);
    }

    private void LexCharLiteral()
    {
        var start = _pos;
        var line = _line;
        var col = _col;
        Advance(); // opening quote
        char value = '\0';
        var count = 0;
        while (_pos < _text.Length && _text[_pos] != '\'' && _text[_pos] != '\n' && _text[_pos] != '\r')
        {
            if (_text[_pos] == '\\')
            {
                var escape = ReadEscape(start, line, col);
                if (escape is not null)
                {
                    value = escape.Value;
                    count++;
                }
                continue;
            }
            value = _text[_pos];
            count++;
            Advance();
        }
        if (_pos >= _text.Length || _text[_pos] != '\'')
        {
            var badSpan = new SourceSpan(_source.FilePath, start, _pos - start, line, col);
            Report("VEY1025", "Unterminated character literal.", badSpan);
            Emit(TokenKind.Char, _text[start.._pos], badSpan, value);
            return;
        }
        Advance();
        var span = new SourceSpan(_source.FilePath, start, _pos - start, line, col);
        if (count != 1)
            Report("VEY1026", "Character literal must contain exactly one character.", span);
        Emit(TokenKind.Char, _text[start.._pos], span, value, rawText: _text[start.._pos]);
    }

    private char? ReadEscape(int literalStart, int literalLine, int literalCol)
    {
        Advance(); // backslash
        if (_pos >= _text.Length)
            return null;
        var c = _text[_pos];
        Advance();
        switch (c)
        {
            case 'n': return '\n';
            case 't': return '\t';
            case 'r': return '\r';
            case '0': return '\0';
            case 'b': return '\b';
            case 'f': return '\f';
            case '\\': return '\\';
            case '"': return '"';
            case '\'': return '\'';
            case '`': return '`';
            case '$': return '$';
            case 'u':
            case 'x':
            {
                var digits = c == 'u' ? 4 : 2;
                if (_pos + digits <= _text.Length)
                {
                    var hex = _text.Substring(_pos, digits);
                    if (int.TryParse(hex, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out var code))
                    {
                        for (var i = 0; i < digits; i++) Advance();
                        return (char)code;
                    }
                }
                Report("VEY1027", "Invalid unicode escape sequence.", new SourceSpan(_source.FilePath, literalStart, _pos - literalStart, literalLine, literalCol));
                return null;
            }
            default:
                Report("VEY1028", $"Unknown escape sequence '\\{c}'.", new SourceSpan(_source.FilePath, literalStart, _pos - literalStart, literalLine, literalCol));
                return c;
        }
    }

    private void LexOperatorOrPunctuation()
    {
        var start = _pos;
        var line = _line;
        var col = _col;
        var c = _text[_pos];
        var next = Peek(1);
        var next2 = Peek(2);

        TokenKind kind;
        var length = 1;
        switch (c)
        {
            case '(': kind = TokenKind.LParen; _parenDepth++; break;
            case ')': kind = TokenKind.RParen; if (_parenDepth > 0) _parenDepth--; break;
            case '{': kind = TokenKind.LBrace; _braceDepth++; break;
            case '}': kind = TokenKind.RBrace; if (_braceDepth > 0) _braceDepth--; break;
            case '[': kind = TokenKind.LBracket; _parenDepth++; break;
            case ']': kind = TokenKind.RBracket; if (_parenDepth > 0) _parenDepth--; break;
            case ',': kind = TokenKind.Comma; break;
            case ';': kind = TokenKind.Semicolon; break;
            case '@': kind = TokenKind.At; break;
            case ':': kind = TokenKind.Colon; break;
            case '~': kind = TokenKind.Tilde; break;
            case '.':
                if (next == '.' && next2 == '=') { kind = TokenKind.DotDotEquals; length = 3; }
                else if (next == '.' && next2 == '.') { kind = TokenKind.Ellipsis; length = 3; }
                else if (next == '.') { kind = TokenKind.DotDot; length = 2; }
                else { kind = TokenKind.Dot; }
                break;
            case '?': kind = next == '?' ? TokenKind.QuestionQuestion : TokenKind.Question; length = next == '?' ? 2 : 1; break;
            case '+':
                if (next == '+') { kind = TokenKind.PlusPlus; length = 2; }
                else if (next == '=') { kind = TokenKind.PlusEquals; length = 2; }
                else kind = TokenKind.Plus;
                break;
            case '-':
                if (next == '>') { kind = TokenKind.Arrow; length = 2; }
                else if (next == '-') { kind = TokenKind.MinusMinus; length = 2; }
                else if (next == '=') { kind = TokenKind.MinusEquals; length = 2; }
                else kind = TokenKind.Minus;
                break;
            case '*':
                if (next == '*') { kind = next2 == '=' ? TokenKind.PowerEquals : TokenKind.Power; length = next2 == '=' ? 3 : 2; }
                else if (next == '=') { kind = TokenKind.StarEquals; length = 2; }
                else kind = TokenKind.Star;
                break;
            case '/':
                if (next == '=') { kind = TokenKind.SlashEquals; length = 2; }
                else kind = TokenKind.Slash;
                break;
            case '%':
                if (next == '=') { kind = TokenKind.PercentEquals; length = 2; }
                else kind = TokenKind.Percent;
                break;
            case '=':
                if (next == '=') { kind = TokenKind.EqualEqual; length = 2; }
                else if (next == '>') { kind = TokenKind.FatArrow; length = 2; }
                else kind = TokenKind.Equals;
                break;
            case '!':
                if (next == '=') { kind = TokenKind.BangEquals; length = 2; }
                else kind = TokenKind.Bang;
                break;
            case '<':
                if (next == '=') { kind = TokenKind.LessEqual; length = 2; }
                else if (next == '<') { kind = next2 == '=' ? TokenKind.LessLessEquals : TokenKind.LessLess; length = next2 == '=' ? 3 : 2; }
                else kind = TokenKind.Less;
                break;
            case '>':
                if (next == '=') { kind = TokenKind.GreaterEqual; length = 2; }
                else if (next == '>') { kind = next2 == '=' ? TokenKind.GreaterGreaterEquals : TokenKind.GreaterGreater; length = next2 == '=' ? 3 : 2; }
                else kind = TokenKind.Greater;
                break;
            case '&':
                if (next == '&') { kind = TokenKind.AmpAmp; length = 2; }
                else if (next == '=') { kind = TokenKind.AmpEquals; length = 2; }
                else kind = TokenKind.Amp;
                break;
            case '|':
                if (next == '|') { kind = TokenKind.PipePipe; length = 2; }
                else if (next == '=') { kind = TokenKind.PipeEquals; length = 2; }
                else kind = TokenKind.Pipe;
                break;
            case '^':
                if (next == '=') { kind = TokenKind.CaretEquals; length = 2; }
                else kind = TokenKind.Caret;
                break;
            default:
            {
                var span = new SourceSpan(_source.FilePath, start, 1, line, col);
                Report("VEY1001", $"Unexpected character '{c}'.", span);
                Advance();
                Emit(TokenKind.Unknown, c.ToString(), span);
                return;
            }
        }

        for (var i = 0; i < length; i++) Advance();
        Emit(kind, _text[start.._pos], new SourceSpan(_source.FilePath, start, _pos - start, line, col));
    }

    private void Emit(TokenKind kind, string text, SourceSpan span, object? value = null, bool isKeyword = false, string? rawText = null)
    {
        _tokens.Add(new Token(kind, text, span, value, isKeyword));
        if (rawText is not null)
        {
            // The raw text is stored for literal fidelity in the parser via Token.Value only;
            // number literals keep their raw text in Token.Text and the parser stores it on the AST node.
        }
    }

    private SourceSpan CurrentSpan(int length) => new(_source.FilePath, _pos, length, _line, _col);

    private void Report(string code, string message, SourceSpan span)
    {
        _diagnostics.Add(new Diagnostic(code, DiagnosticSeverity.Error, message, span));
    }

    private char Peek(int offset)
    {
        var index = _pos + offset;
        return index < _text.Length ? _text[index] : '\0';
    }

    private void Advance()
    {
        if (_pos >= _text.Length) return;
        var c = _text[_pos];
        _pos++;
        if (c == '\n')
        {
            _line++;
            _col = 1;
        }
        else
        {
            _col++;
        }
    }

    private static bool IsIdentifierStart(char c) => c == '_' || char.IsLetter(c);
    private static bool IsIdentifierPart(char c) => c == '_' || char.IsLetterOrDigit(c);
    private static bool IsHexDigit(char c) => char.IsDigit(c) || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
}
