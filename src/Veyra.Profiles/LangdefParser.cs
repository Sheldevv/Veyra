using System.Text;
using System.Text.RegularExpressions;
using Veyra.Core;
using Veyra.Core.Diagnostics;
using Veyra.Core.Symbols;

namespace Veyra.Profiles;

/// <summary>Declarative changes to a profile, as written in a .langdef file.</summary>
public sealed class ProfilePatch
{
    public string Name { get; set; } = "";
    public SourceSpan NameSpan { get; set; }
    public string? BaseName { get; set; }
    public SourceSpan BaseSpan { get; set; }
    public string Description { get; set; } = "";
    public string? Version { get; set; }
    public BlockStyle? BlockStyle { get; set; }
    public SourceSpan BlockStyleSpan { get; set; }
    public List<VariableTemplate>? MutableTemplates { get; set; }
    public List<VariableTemplate>? ImmutableTemplates { get; set; }
    public Dictionary<string, string> Keywords { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, VariableScopeKind> ScopeMappings { get; } = new(StringComparer.Ordinal);
    public string? SourcePath { get; set; }
    public bool IsBuiltIn { get; set; }
}

public sealed class LangdefParseResult
{
    public List<ProfilePatch> Profiles { get; } = new();
    public List<Diagnostic> Diagnostics { get; } = new();
}

/// <summary>Parser and validator for declarative <c>.langdef</c> language profile files.</summary>
public static class LangdefParser
{
    private static readonly Regex ProfileNameRegex = new("^[A-Za-z_][A-Za-z0-9_-]*$", RegexOptions.Compiled);
    private static readonly Regex KeywordWordRegex = new("^[A-Za-z_][A-Za-z0-9_]*$", RegexOptions.Compiled);

    public static LangdefParseResult Parse(string text, string filePath = "")
    {
        var scanner = new Scanner(new SourceText(text, filePath));
        var tokens = scanner.Scan();
        var result = new LangdefParseResult();
        result.Diagnostics.AddRange(scanner.Diagnostics);
        var parser = new Parser(tokens, filePath, result);
        parser.ParseDocument();
        return result;
    }

    public static LangdefParseResult ParseFile(string path)
    {
        try
        {
            return Parse(File.ReadAllText(path), path);
        }
        catch (IOException ex)
        {
            var result = new LangdefParseResult();
            result.Diagnostics.Add(new Diagnostic("VEY4100", DiagnosticSeverity.Error, $"Cannot read profile file: {ex.Message}", SourceSpan.Synthetic()));
            return result;
        }
    }

    private enum LKind { Identifier, String, LBrace, RBrace, LBracket, RBracket, Equals, Comma, EndOfFile }

    private sealed record LToken(LKind Kind, string Text, SourceSpan Span);

    private sealed class Scanner
    {
        private readonly SourceText _source;
        private readonly string _text;
        private readonly List<LToken> _tokens = new();
        public List<Diagnostic> Diagnostics { get; } = new();
        private int _pos;
        private int _line = 1;
        private int _col = 1;

        public Scanner(SourceText source)
        {
            _source = source;
            _text = source.Text;
        }

        public List<LToken> Scan()
        {
            while (_pos < _text.Length)
            {
                var c = _text[_pos];
                if (char.IsWhiteSpace(c)) { Advance(); continue; }
                if (c == '#') { SkipLine(); continue; }
                if (c == '/' && Peek(1) == '/') { SkipLine(); continue; }
                if (c == '/' && Peek(1) == '*') { SkipBlockComment(); continue; }

                var startPos = _pos;
                var line = _line;
                var col = _col;

                if (c == '"')
                {
                    Advance();
                    var sb = new StringBuilder();
                    var closed = false;
                    while (_pos < _text.Length)
                    {
                        var s = _text[_pos];
                        if (s == '"') { Advance(); closed = true; break; }
                        if (s == '\n' || s == '\r') break;
                        if (s == '\\' && _pos + 1 < _text.Length)
                        {
                            Advance();
                            var esc = _text[_pos];
                            sb.Append(esc switch
                            {
                                'n' => '\n',
                                't' => '\t',
                                'r' => '\r',
                                '\\' => '\\',
                                '"' => '"',
                                _ => esc,
                            });
                            Advance();
                        }
                        else
                        {
                            sb.Append(s);
                            Advance();
                        }
                    }
                    var span = new SourceSpan(_source.FilePath, startPos, _pos - startPos, line, col);
                    if (!closed)
                        Diagnostics.Add(new Diagnostic("VEY4110", DiagnosticSeverity.Error, "Unterminated string in profile file.", span));
                    _tokens.Add(new LToken(LKind.String, sb.ToString(), span));
                    continue;
                }

                if (char.IsLetter(c) || c == '_')
                {
                    while (_pos < _text.Length && (char.IsLetterOrDigit(_text[_pos]) || _text[_pos] == '_')) Advance();
                    var span = new SourceSpan(_source.FilePath, startPos, _pos - startPos, line, col);
                    _tokens.Add(new LToken(LKind.Identifier, _text[startPos.._pos], span));
                    continue;
                }

                LKind? kind = c switch
                {
                    '{' => LKind.LBrace,
                    '}' => LKind.RBrace,
                    '[' => LKind.LBracket,
                    ']' => LKind.RBracket,
                    '=' => LKind.Equals,
                    ',' => LKind.Comma,
                    _ => null,
                };
                if (kind is null)
                {
                    var span = new SourceSpan(_source.FilePath, startPos, 1, line, col);
                    Diagnostics.Add(new Diagnostic("VEY4111", DiagnosticSeverity.Error, $"Unexpected character '{c}' in profile file.", span));
                    Advance();
                    continue;
                }
                Advance();
                _tokens.Add(new LToken(kind.Value, c.ToString(), new SourceSpan(_source.FilePath, startPos, 1, line, col)));
            }

            _tokens.Add(new LToken(LKind.EndOfFile, "", new SourceSpan(_source.FilePath, _pos, 0, _line, _col)));
            return _tokens;
        }

        private void SkipLine()
        {
            while (_pos < _text.Length && _text[_pos] != '\n') Advance();
        }

        private void SkipBlockComment()
        {
            var startPos = _pos;
            var line = _line;
            var col = _col;
            Advance();
            Advance();
            while (_pos < _text.Length && !(_text[_pos] == '*' && Peek(1) == '/')) Advance();
            if (_pos >= _text.Length)
            {
                Diagnostics.Add(new Diagnostic("VEY4112", DiagnosticSeverity.Error, "Unterminated block comment in profile file.", new SourceSpan(_source.FilePath, startPos, _pos - startPos, line, col)));
                return;
            }
            Advance();
            Advance();
        }

        private char Peek(int offset) => _pos + offset < _text.Length ? _text[_pos + offset] : '\0';

        private void Advance()
        {
            if (_pos >= _text.Length) return;
            var c = _text[_pos];
            _pos++;
            if (c == '\n') { _line++; _col = 1; } else { _col++; }
        }
    }

    private sealed class ParseAbort : Exception { }

    private sealed class Parser
    {
        private readonly List<LToken> _tokens;
        private readonly List<Diagnostic> _diagnostics;
        private readonly LangdefParseResult _result;
        private readonly string _filePath;
        private int _pos;

        public Parser(List<LToken> tokens, string filePath, LangdefParseResult result)
        {
            _tokens = tokens;
            _filePath = filePath;
            _result = result;
            _diagnostics = result.Diagnostics;
        }

        private LToken Current => _tokens[Math.Min(_pos, _tokens.Count - 1)];
        private LToken Previous => _tokens[Math.Max(0, _pos - 1)];

        private LToken Advance()
        {
            var token = Current;
            if (_pos < _tokens.Count - 1) _pos++;
            return token;
        }

        private void Error(string code, string message, SourceSpan span) =>
            _diagnostics.Add(new Diagnostic(code, DiagnosticSeverity.Error, message, span));

        private void Warning(string code, string message, SourceSpan span) =>
            _diagnostics.Add(new Diagnostic(code, DiagnosticSeverity.Warning, message, span));

        private bool IsIdentifier(string text) => Current.Kind == LKind.Identifier && Current.Text == text;

        private void Expect(LKind kind, string what)
        {
            if (Current.Kind != kind)
            {
                Error("VEY4120", $"Expected {what}, found '{Describe(Current)}'.", Current.Span);
                throw new ParseAbort();
            }
            Advance();
        }

        private static string Describe(LToken token) => token.Kind == LKind.EndOfFile ? "end of file" : token.Text;

        public void ParseDocument()
        {
            while (Current.Kind != LKind.EndOfFile)
            {
                if (IsIdentifier("profile"))
                {
                    try
                    {
                        ParseProfile();
                    }
                    catch (ParseAbort)
                    {
                        SkipToNextProfile();
                    }
                }
                else
                {
                    Error("VEY4121", $"Expected 'profile', found '{Describe(Current)}'.", Current.Span);
                    Advance();
                }
            }
        }

        private void SkipToNextProfile()
        {
            while (Current.Kind != LKind.EndOfFile && !IsIdentifier("profile")) Advance();
        }

        private void ParseProfile()
        {
            Advance(); // profile
            var nameToken = Current;
            Expect(LKind.String, "profile name string");
            var patch = new ProfilePatch
            {
                Name = nameToken.Text,
                NameSpan = nameToken.Span,
                SourcePath = _filePath,
            };

            if (IsIdentifier("extends"))
            {
                Advance();
                var baseToken = Current;
                Expect(LKind.String, "base profile name string");
                patch.BaseName = baseToken.Text;
                patch.BaseSpan = baseToken.Span;
            }

            Expect(LKind.LBrace, "'{'");
            ParseProfileBody(patch);
            Expect(LKind.RBrace, "'}'");

            Validate(patch);
            _result.Profiles.Add(patch);
        }

        private void ParseProfileBody(ProfilePatch patch)
        {
            while (Current.Kind != LKind.RBrace && Current.Kind != LKind.EndOfFile)
            {
                if (Current.Kind != LKind.Identifier)
                {
                    Error("VEY4122", $"Expected a profile setting, found '{Describe(Current)}'.", Current.Span);
                    Advance();
                    continue;
                }
                var key = Advance();
                switch (key.Text)
                {
                    case "description":
                        Expect(LKind.Equals, "'='");
                        patch.Description = Current.Kind == LKind.String ? Advance().Text : ExpectStringAfterEquals();
                        break;
                    case "version":
                        Expect(LKind.Equals, "'='");
                        patch.Version = Current.Kind == LKind.String ? Advance().Text : ExpectStringAfterEquals();
                        break;
                    case "syntax":
                        Expect(LKind.LBrace, "'{'");
                        ParseSyntaxBody(patch);
                        Expect(LKind.RBrace, "'}'");
                        break;
                    default:
                        Error("VEY4123", $"Unknown profile setting '{key.Text}'.", key.Span);
                        SkipSettingValue();
                        break;
                }
            }
        }

        private void ParseSyntaxBody(ProfilePatch patch)
        {
            while (Current.Kind != LKind.RBrace && Current.Kind != LKind.EndOfFile)
            {
                if (Current.Kind != LKind.Identifier)
                {
                    Error("VEY4122", $"Expected a syntax setting, found '{Describe(Current)}'.", Current.Span);
                    Advance();
                    continue;
                }
                var key = Advance();
                switch (key.Text)
                {
                    case "block_style":
                    {
                        Expect(LKind.Equals, "'='");
                        var valueToken = Current;
                        if (valueToken.Kind != LKind.String)
                        {
                            Error("VEY4124", "Expected a block style string (\"brace\", \"layout\" or \"keyword\").", valueToken.Span);
                            SkipSettingValue();
                            break;
                        }
                        Advance();
                        patch.BlockStyleSpan = valueToken.Span;
                        switch (valueToken.Text)
                        {
                            case "brace": patch.BlockStyle = BlockStyle.Brace; break;
                            case "layout": patch.BlockStyle = BlockStyle.Layout; break;
                            case "keyword": patch.BlockStyle = BlockStyle.Keyword; break;
                            default:
                                Error("VEY4125", $"Unknown block style '{valueToken.Text}'. Use \"brace\", \"layout\" or \"keyword\".", valueToken.Span);
                                break;
                        }
                        break;
                    }
                    case "variable":
                        Expect(LKind.LBrace, "'{'");
                        ParseVariableBody(patch);
                        Expect(LKind.RBrace, "'}'");
                        break;
                    case "keywords":
                        Expect(LKind.LBrace, "'{'");
                        ParseKeywordsBody(patch);
                        Expect(LKind.RBrace, "'}'");
                        break;
                    default:
                        Error("VEY4126", $"Unknown syntax setting '{key.Text}'.", key.Span);
                        SkipSettingValue();
                        break;
                }
            }
        }

        private string ExpectStringAfterEquals()
        {
            Error("VEY4124", "Expected a string value.", Current.Span);
            return "";
        }

        private void ParseVariableBody(ProfilePatch patch)
        {
            while (Current.Kind != LKind.RBrace && Current.Kind != LKind.EndOfFile)
            {
                if (Current.Kind != LKind.Identifier)
                {
                    Error("VEY4122", $"Expected a variable setting, found '{Describe(Current)}'.", Current.Span);
                    Advance();
                    continue;
                }
                var key = Advance();
                switch (key.Text)
                {
                    case "mutable":
                        Expect(LKind.Equals, "'='");
                        patch.MutableTemplates = ParseTemplateList(isImmutable: false, key.Span);
                        break;
                    case "immutable":
                        Expect(LKind.Equals, "'='");
                        patch.ImmutableTemplates = ParseTemplateList(isImmutable: true, key.Span);
                        break;
                    case "scope":
                        Expect(LKind.LBrace, "'{'");
                        ParseScopeBody(patch);
                        Expect(LKind.RBrace, "'}'");
                        break;
                    default:
                        Error("VEY4127", $"Unknown variable setting '{key.Text}'.", key.Span);
                        SkipSettingValue();
                        break;
                }
            }
        }

        private List<VariableTemplate> ParseTemplateList(bool isImmutable, SourceSpan keySpan)
        {
            var templates = new List<VariableTemplate>();
            if (Current.Kind == LKind.String)
            {
                var token = Advance();
                var template = VariableTemplate.TryParse(token.Text, isImmutable, _diagnostics, token.Span);
                if (template is not null) templates.Add(template);
                return templates;
            }
            if (Current.Kind == LKind.LBracket)
            {
                Advance();
                while (Current.Kind != LKind.RBracket && Current.Kind != LKind.EndOfFile)
                {
                    if (Current.Kind == LKind.Comma) { Advance(); continue; }
                    if (Current.Kind != LKind.String)
                    {
                        Error("VEY4128", $"Expected a template string, found '{Describe(Current)}'.", Current.Span);
                        Advance();
                        continue;
                    }
                    var token = Advance();
                    var template = VariableTemplate.TryParse(token.Text, isImmutable, _diagnostics, token.Span);
                    if (template is not null) templates.Add(template);
                }
                Expect(LKind.RBracket, "']'");
                return templates;
            }
            Error("VEY4128", "Expected a template string or a list of template strings.", Current.Span);
            SkipSettingValue();
            return templates;
        }

        private void ParseScopeBody(ProfilePatch patch)
        {
            while (Current.Kind != LKind.RBrace && Current.Kind != LKind.EndOfFile)
            {
                if (Current.Kind == LKind.Comma) { Advance(); continue; }
                if (Current.Kind != LKind.String)
                {
                    Error("VEY4129", $"Expected a scope keyword string, found '{Describe(Current)}'.", Current.Span);
                    Advance();
                    continue;
                }
                var keywordToken = Advance();
                Expect(LKind.Equals, "'='");
                if (Current.Kind != LKind.String)
                {
                    Error("VEY4130", "Expected a scope value string (\"block\" or \"function\").", Current.Span);
                    SkipSettingValue();
                    continue;
                }
                var valueToken = Advance();
                VariableScopeKind scope;
                switch (valueToken.Text)
                {
                    case "block": scope = VariableScopeKind.Block; break;
                    case "function": scope = VariableScopeKind.Function; break;
                    default:
                        Error("VEY4130", $"Invalid scope '{valueToken.Text}' for keyword '{keywordToken.Text}'. Use \"block\" or \"function\".", valueToken.Span);
                        continue;
                }
                if (!patch.ScopeMappings.TryAdd(keywordToken.Text, scope))
                    Error("VEY4131", $"Duplicate scope mapping for keyword '{keywordToken.Text}'.", keywordToken.Span);
            }
        }

        private void ParseKeywordsBody(ProfilePatch patch)
        {
            while (Current.Kind != LKind.RBrace && Current.Kind != LKind.EndOfFile)
            {
                if (Current.Kind == LKind.Comma) { Advance(); continue; }
                if (Current.Kind != LKind.Identifier)
                {
                    Error("VEY4132", $"Expected a keyword role, found '{Describe(Current)}'.", Current.Span);
                    Advance();
                    continue;
                }
                var roleToken = Advance();
                Expect(LKind.Equals, "'='");
                if (Current.Kind != LKind.String)
                {
                    Error("VEY4133", $"Expected a keyword string for role '{roleToken.Text}'.", Current.Span);
                    SkipSettingValue();
                    continue;
                }
                var wordToken = Advance();
                if (!KeywordRoles.All.Contains(roleToken.Text))
                {
                    Error("VEY4134", $"Unknown keyword role '{roleToken.Text}'.", roleToken.Span);
                    continue;
                }
                if (!KeywordWordRegex.IsMatch(wordToken.Text))
                {
                    Error("VEY4135", $"Invalid keyword '{wordToken.Text}' for role '{roleToken.Text}'. Keywords must be identifier-like words.", wordToken.Span);
                    continue;
                }
                if (!patch.Keywords.TryAdd(roleToken.Text, wordToken.Text))
                    Error("VEY4136", $"Duplicate keyword role '{roleToken.Text}'.", roleToken.Span);
            }
        }

        private void SkipSettingValue()
        {
            // Skip a simple value or a balanced brace block.
            if (Current.Kind == LKind.LBrace)
            {
                var depth = 0;
                while (Current.Kind != LKind.EndOfFile)
                {
                    if (Current.Kind == LKind.LBrace) depth++;
                    else if (Current.Kind == LKind.RBrace)
                    {
                        depth--;
                        Advance();
                        if (depth <= 0) return;
                        continue;
                    }
                    Advance();
                }
                return;
            }
            if (Current.Kind is LKind.String or LKind.Equals or LKind.LBracket or LKind.RBracket or LKind.Comma)
                Advance();
        }

        private void Validate(ProfilePatch patch)
        {
            if (!ProfileNameRegex.IsMatch(patch.Name))
                Error("VEY4140", $"Invalid profile name '{patch.Name}'. Use letters, digits, '_' or '-'.", patch.NameSpan);
            else if (patch.Name == "Default")
                Error("VEY4141", "The profile name 'Default' is reserved for the built-in default profile.", patch.NameSpan);

            if (patch.BaseName is not null && !ProfileNameRegex.IsMatch(patch.BaseName))
                Error("VEY4142", $"Invalid base profile name '{patch.BaseName}'.", patch.BaseSpan);

            if (patch.MutableTemplates is not null && patch.ImmutableTemplates is not null)
            {
                if (patch.MutableTemplates.Count == 0 && patch.ImmutableTemplates.Count == 0 && patch.BlockStyle is not null)
                    Warning("VEY4143", "Profile defines no variable templates; variable declarations will not be recognized.", patch.NameSpan);
                foreach (var mutable in patch.MutableTemplates)
                {
                    if (patch.ImmutableTemplates.Any(i => i.Raw == mutable.Raw))
                        Warning("VEY4144", $"Template '{mutable.Raw}' is listed as both mutable and immutable; the mutable rule wins.", patch.NameSpan);
                }
            }

            var mutableKeywords = new HashSet<string>(StringComparer.Ordinal);
            var allTemplates = (patch.MutableTemplates ?? new()).Concat(patch.ImmutableTemplates ?? new()).ToList();
            foreach (var template in allTemplates)
            {
                var leading = template.LeadingKeyword;
                if (leading is not null) mutableKeywords.Add(leading);
            }
            foreach (var scope in patch.ScopeMappings)
            {
                if (patch.MutableTemplates is not null && !mutableKeywords.Contains(scope.Key))
                    Error("VEY4145", $"Scope mapping '{scope.Key}' does not match the leading keyword of any mutable template.", patch.NameSpan);
            }

            // Duplicate keyword words for different roles are not allowed.
            var seenWords = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var pair in patch.Keywords)
            {
                if (seenWords.TryGetValue(pair.Value, out var existing) && existing != pair.Key)
                    Error("VEY4146", $"Keyword '{pair.Value}' is assigned to both '{existing}' and '{pair.Key}'.", patch.NameSpan);
                else
                    seenWords[pair.Value] = pair.Key;
            }
        }
    }
}
