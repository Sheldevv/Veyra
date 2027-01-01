using System.Text;
using Veyra.Core;
using Veyra.Core.Diagnostics;
using Veyra.Core.Syntax;
using Veyra.Lexing;
using Veyra.Profiles;

namespace Veyra.Parsing;

/// <summary>
/// Shared recursive-descent parser infrastructure: expressions, types, patterns, declarations and
/// profile-driven variable templates. Block and statement syntax is supplied by profile frontends.
/// </summary>
public abstract class ParserBase
{
    protected readonly SourceText Source;
    protected readonly LanguageProfile Profile;
    protected readonly List<Token> Tokens;
    protected readonly DiagnosticBag Diagnostics;
    protected readonly HashSet<string> ReservedWords;
    protected int Pos;

    protected ParserBase(SourceText source, LanguageProfile profile, List<Token> tokens, DiagnosticBag diagnostics)
    {
        Source = source;
        Profile = profile;
        Tokens = tokens;
        Diagnostics = diagnostics;

        ReservedWords = new HashSet<string>(StringComparer.Ordinal);
        var roles = new List<string>
        {
            "function", "return", "if", "else", "while", "for", "in", "loop", "break", "continue",
            "class", "extends", "override", "struct", "enum", "self", "super", "import", "using", "as",
            "switch", "case", "default", "match", "try", "catch", "finally", "throw", "new",
            "true", "false", "null", "public", "private", "internal", "static", "namespace",
        };
        if (profile.BlockStyle == BlockStyle.Layout) roles.Add("elif");
        if (profile.BlockStyle == BlockStyle.Keyword)
        {
            roles.Add("elif");
            roles.Add("then");
            roles.Add("do");
            roles.Add("end");
        }
        foreach (var role in roles) ReservedWords.Add(profile.Keyword(role));
        foreach (var op in KeywordRoles.OptionalOperators)
        {
            var word = profile.OperatorWord(op);
            if (word is not null) ReservedWords.Add(word);
        }
        foreach (var template in profile.AllVariableTemplates)
        {
            foreach (var word in template.LiteralWords) ReservedWords.Add(word);
        }
    }

    // -----------------------------------------------------------------------
    // Token helpers
    // -----------------------------------------------------------------------

    protected Token Current => Tokens[Math.Min(Pos, Tokens.Count - 1)];
    protected Token Previous => Tokens[Math.Max(0, Pos - 1)];
    protected Token Peek(int offset) => Tokens[Math.Min(Pos + offset, Tokens.Count - 1)];
    protected bool AtEnd => Current.Kind == TokenKind.EndOfFile;

    protected Token Advance()
    {
        var token = Current;
        if (Pos < Tokens.Count - 1) Pos++;
        return token;
    }

    protected bool Check(TokenKind kind) => Current.Kind == kind;
    protected bool Check(TokenKind kind, int offset) => Peek(offset).Kind == kind;
    protected bool CheckWord(string word) => Current.Kind == TokenKind.Identifier && Current.Text == word;

    protected bool CheckKeyword(string role)
    {
        var word = Profile.Keyword(role);
        return Current.Kind == TokenKind.Identifier && Current.Text == word;
    }

    protected bool CheckKeyword(string role, int offset)
    {
        var token = Peek(offset);
        return token.Kind == TokenKind.Identifier && token.Text == Profile.Keyword(role);
    }

    protected bool Match(TokenKind kind)
    {
        if (!Check(kind)) return false;
        Advance();
        return true;
    }

    protected bool MatchKeyword(string role)
    {
        if (!CheckKeyword(role)) return false;
        Advance();
        return true;
    }

    protected Token ExpectKeyword(string role)
    {
        if (CheckKeyword(role)) return Advance();
        var word = Profile.Keyword(role);
        Error("VEY2003", $"Expected keyword '{word}', found '{Describe(Current)}'.", Current.Span);
        return new Token(TokenKind.Identifier, word, Current.Span, null, true);
    }

    protected Token Expect(TokenKind kind, string message)
    {
        if (Check(kind)) return Advance();
        Error("VEY2001", $"{message} Found '{Describe(Current)}'.", Current.Span);
        return new Token(kind, "", Current.Span);
    }

    protected bool IsIdentifier(Token token) =>
        token.Kind == TokenKind.Identifier && !ReservedWords.Contains(token.Text);

    protected Token ExpectIdentifier(string what)
    {
        if (IsIdentifier(Current)) return Advance();
        Error("VEY2002", $"Expected {what}, found '{Describe(Current)}'.", Current.Span);
        return new Token(TokenKind.Identifier, "", Current.Span);
    }

    protected string Describe(Token token) => token.Kind switch
    {
        TokenKind.EndOfFile => "end of file",
        TokenKind.Newline => "newline",
        TokenKind.Indent => "indentation",
        TokenKind.Dedent => "end of indentation",
        _ => token.Text,
    };

    protected void Error(string code, string message, SourceSpan span) =>
        Diagnostics.Error(code, message, span);

    protected void SkipNewlines()
    {
        while (Check(TokenKind.Newline)) Advance();
    }

    protected void SkipNewlinesAndSemicolons()
    {
        while (Check(TokenKind.Newline) || Check(TokenKind.Semicolon)) Advance();
    }

    protected virtual bool IsBlockBoundaryKeyword() => false;

    protected virtual bool IsStatementBoundaryToken()
    {
        if (Check(TokenKind.Newline) || Check(TokenKind.Semicolon) || Check(TokenKind.RBrace)
            || Check(TokenKind.EndOfFile) || Check(TokenKind.Dedent))
            return true;
        return IsBlockBoundaryKeyword();
    }

    protected virtual void ExpectStatementSeparator()
    {
        var consumed = false;
        while (Check(TokenKind.Newline) || Check(TokenKind.Semicolon))
        {
            Advance();
            consumed = true;
        }
        if (consumed) return;
        if (AtEnd || Check(TokenKind.RBrace) || Check(TokenKind.Dedent)) return;
        if (IsBlockBoundaryKeyword()) return;
        Error("VEY2100", $"Expected ';' or a newline, found '{Describe(Current)}'.", Current.Span);
    }

    // -----------------------------------------------------------------------
    // Compilation unit and declarations
    // -----------------------------------------------------------------------

    public CompilationUnit ParseCompilationUnit()
    {
        var unit = new CompilationUnit(Source.WholeSpan(), Source.FilePath);
        SkipNewlinesAndSemicolons();
        while (!AtEnd)
        {
            var before = Pos;
            if (Check(TokenKind.Indent) || Check(TokenKind.Dedent))
            {
                Error("VEY2101", "Unexpected indentation at the top level.", Current.Span);
                Advance();
                SkipNewlinesAndSemicolons();
                continue;
            }
            if (CheckKeyword("import"))
            {
                unit.Imports.Add(ParseImportDirective());
            }
            else if (CheckKeyword("using"))
            {
                unit.Usings.Add(ParseUsingDirective());
            }
            else if (IsTopLevelDeclarationStart())
            {
                unit.Declarations.Add(ParseDeclaration());
            }
            else
            {
                unit.TopLevelStatements.Add(ParseStatement());
            }
            ExpectStatementSeparator();
            SkipNewlinesAndSemicolons();
            if (Pos == before && !AtEnd)
            {
                Error("VEY2015", $"Unexpected '{Describe(Current)}' at the top level.", Current.Span);
                Advance();
                SkipNewlinesAndSemicolons();
            }
        }
        return unit;
    }

    private static readonly string[] DeclarationModifierRoles = { "public", "private", "internal", "static" };

    protected bool IsDeclarationModifierAt(int offset = 0)
    {
        foreach (var role in DeclarationModifierRoles)
        {
            if (CheckKeyword(role, offset)) return true;
        }
        return false;
    }

    protected int SkipDeclarationModifiers(int offset = 0)
    {
        while (IsDeclarationModifierAt(offset)) offset++;
        return offset;
    }

    protected (Visibility Visibility, bool IsStatic) ParseDeclarationModifiers(bool allowStatic)
    {
        var visibility = Visibility.Internal;
        var present = false;
        var isStatic = false;
        while (true)
        {
            Visibility? next = null;
            if (CheckKeyword("public")) next = Visibility.Public;
            else if (CheckKeyword("private")) next = Visibility.Private;
            else if (CheckKeyword("internal")) next = Visibility.Internal;
            if (next is not null)
            {
                var tok = Advance();
                if (present) Error("VEY2118", "A declaration can have only one visibility modifier.", tok.Span);
                visibility = next.Value;
                present = true;
                continue;
            }
            if (CheckKeyword("static"))
            {
                var tok = Advance();
                if (!allowStatic) Error("VEY2119", "'static' is not allowed on this declaration.", tok.Span);
                if (isStatic) Error("VEY2118", "Duplicate 'static' modifier.", tok.Span);
                isStatic = true;
                continue;
            }
            break;
        }
        return (visibility, isStatic);
    }

    protected bool IsTopLevelDeclarationStart()
    {
        var offset = SkipDeclarationModifiers();
        if (CheckKeyword("function", offset) || CheckKeyword("class", offset) || CheckKeyword("struct", offset) || CheckKeyword("enum", offset) || CheckKeyword("namespace", offset))
            return true;
        if (CheckKeyword("override", offset) && CheckKeyword("function", offset + 1)) return true;
        return false;
    }

    protected Declaration ParseDeclaration()
    {
        var (visibility, isStatic) = ParseDeclarationModifiers(allowStatic: false);
        Declaration decl;
        if (CheckKeyword("override"))
        {
            var kw = Advance();
            Error("VEY2102", "'override' is only valid on class methods.", kw.Span);
            decl = ParseFunctionDeclaration(isOverride: true);
        }
        else if (CheckKeyword("function")) decl = ParseFunctionDeclaration(false);
        else if (CheckKeyword("class")) decl = ParseClassDeclaration();
        else if (CheckKeyword("struct")) decl = ParseStructDeclaration();
        else if (CheckKeyword("enum")) decl = ParseEnumDeclaration();
        else if (CheckKeyword("namespace")) decl = ParseNamespaceDeclaration();
        else
        {
            Error("VEY2103", $"Expected a declaration, found '{Describe(Current)}'.", Current.Span);
            Advance();
            return new FunctionDeclaration("", Current.Span, Current.Span);
        }
        decl.Visibility = visibility;
        if (decl is FunctionDeclaration fn) fn.IsStatic = isStatic;
        return decl;
    }

    protected FunctionDeclaration ParseFunctionDeclaration(bool isOverride)
    {
        var kw = ExpectKeyword("function");
        var nameTok = ExpectIdentifier("function name");
        var decl = new FunctionDeclaration(nameTok.Text, nameTok.Span, SourceSpan.Combine(kw.Span, nameTok.Span))
        {
            IsOverride = isOverride,
        };
        decl.Parameters.AddRange(ParseParameterList());
        if (Match(TokenKind.Arrow))
            decl.ReturnType = ParseType();

        if (Match(TokenKind.Equals))
        {
            decl.ExpressionBody = ParseExpression();
        }
        else
        {
            ParseFunctionBlockBody(decl);
        }
        decl.Span = SourceSpan.Combine(kw.Span, Previous.Span);
        return decl;
    }

    protected abstract void ParseFunctionBlockBody(FunctionDeclaration decl);

    protected NamespaceDeclaration ParseNamespaceDeclaration(string prefix = "")
    {
        var kw = ExpectKeyword("namespace");
        var name = ParseDottedName(out var nameSpan);
        var fullName = prefix.Length == 0 ? name : prefix + "." + name;
        var decl = new NamespaceDeclaration(fullName, nameSpan, SourceSpan.Combine(kw.Span, nameSpan));
        Expect(TokenKind.LBrace, "Expected '{' after the namespace name");
        SkipNewlinesAndSemicolons();
        while (!Check(TokenKind.RBrace) && !AtEnd)
        {
            SkipNewlinesAndSemicolons();
            if (Check(TokenKind.RBrace)) break;
            var before = Pos;
            if (CheckKeyword("namespace"))
            {
                var nested = ParseNamespaceDeclaration(fullName);
                decl.Declarations.Add(nested);
            }
            else if (IsTopLevelDeclarationStart())
            {
                var (visibility, isStatic) = ParseDeclarationModifiers(allowStatic: false);
                Declaration inner;
                if (CheckKeyword("function")) inner = ParseFunctionDeclaration(false);
                else if (CheckKeyword("class")) inner = ParseClassDeclaration();
                else if (CheckKeyword("struct")) inner = ParseStructDeclaration();
                else if (CheckKeyword("enum")) inner = ParseEnumDeclaration();
                else
                {
                    Error("VEY2103", $"Expected a declaration, found '{Describe(Current)}'.", Current.Span);
                    Advance();
                    continue;
                }
                inner.Visibility = visibility;
                if (inner is FunctionDeclaration innerFn) innerFn.IsStatic = isStatic;
                decl.Declarations.Add(inner);
            }
            else
            {
                Error("VEY2120", $"Expected a declaration inside namespace '{fullName}', found '{Describe(Current)}'.", Current.Span);
                SkipToLineEnd();
                if (Pos == before && !AtEnd) Advance();
            }
            ExpectStatementSeparator();
            SkipNewlinesAndSemicolons();
        }
        var close = Expect(TokenKind.RBrace, "Expected '}' after the namespace body");
        decl.Span = SourceSpan.Combine(kw.Span, close.Span);
        return decl;
    }

    protected ClassDeclaration ParseClassDeclaration()
    {
        var kw = ExpectKeyword("class");
        var nameTok = ExpectIdentifier("class name");
        var decl = new ClassDeclaration(nameTok.Text, nameTok.Span, SourceSpan.Combine(kw.Span, nameTok.Span));
        if (Check(TokenKind.LParen))
        {
            decl.HasPrimaryParameterList = true;
            decl.PrimaryParameters.AddRange(ParseParameterList());
        }
        if (MatchKeyword("extends"))
        {
            decl.BaseType = ParseType();
            if (Check(TokenKind.LParen))
            {
                var args = ParseArguments(out _);
                decl.BaseArguments.AddRange(args);
            }
        }
        ParseClassBody(decl);
        decl.Span = SourceSpan.Combine(kw.Span, Previous.Span);
        return decl;
    }

    protected abstract void ParseClassBody(ClassDeclaration decl);

    protected StructDeclaration ParseStructDeclaration()
    {
        var kw = ExpectKeyword("struct");
        var nameTok = ExpectIdentifier("struct name");
        var decl = new StructDeclaration(nameTok.Text, nameTok.Span, SourceSpan.Combine(kw.Span, nameTok.Span));
        ParseStructBody(decl);
        decl.Span = SourceSpan.Combine(kw.Span, Previous.Span);
        return decl;
    }

    protected abstract void ParseStructBody(StructDeclaration decl);

    protected EnumDeclaration ParseEnumDeclaration()
    {
        var kw = ExpectKeyword("enum");
        var nameTok = ExpectIdentifier("enum name");
        var decl = new EnumDeclaration(nameTok.Text, nameTok.Span, SourceSpan.Combine(kw.Span, nameTok.Span));
        if (Match(TokenKind.Colon))
            decl.UnderlyingType = ParseType();
        ParseEnumBody(decl);
        decl.Span = SourceSpan.Combine(kw.Span, Previous.Span);
        return decl;
    }

    protected abstract void ParseEnumBody(EnumDeclaration decl);

    /// <summary>Parses one class/struct member (field or method). Returns null after reporting an error.</summary>
    protected SyntaxNode? ParseClassMember()
    {
        var (visibility, isStatic) = ParseDeclarationModifiers(allowStatic: true);
        var isConst = false;
        while (CheckKeyword("const") || (Current.Kind == TokenKind.Identifier && Current.Text == "const" && Profile.Keyword("const") == "const"))
        {
            if (isConst) Error("VEY2118", "Duplicate 'const' modifier.", Current.Span);
            isConst = true;
            Advance();
        }
        if (CheckKeyword("override") && CheckKeyword("function", 1))
        {
            Advance();
            var overrideFn = ParseFunctionDeclaration(true);
            overrideFn.Visibility = visibility;
            overrideFn.IsStatic = isStatic;
            if (isStatic) Error("VEY2119", "'static' cannot be combined with 'override'.", overrideFn.NameSpan);
            return overrideFn;
        }
        if (CheckKeyword("override"))
        {
            var kw = Advance();
            if (CheckKeyword("function"))
            {
                var overrideFn = ParseFunctionDeclaration(isOverride: true);
                overrideFn.Visibility = visibility;
                return overrideFn;
            }
            Error("VEY2104", "'override' must be followed by a function declaration.", kw.Span);
            return null;
        }
        if (CheckKeyword("function"))
        {
            var fn = ParseFunctionDeclaration(false);
            fn.Visibility = visibility;
            fn.IsStatic = isStatic;
            return fn;
        }

        var nameTok = ExpectIdentifier("field or method name");
        if (nameTok.Text.Length == 0) return null;
        TypeNode? type = null;
        if (Match(TokenKind.Colon))
            type = ParseType();
        Expression? initializer = null;
        if (Match(TokenKind.Equals))
            initializer = ParseExpression();
        if (type is null && initializer is null)
            Error("VEY2105", $"Field '{nameTok.Text}' needs a type annotation or an initializer.", nameTok.Span);
        return new FieldDeclaration(nameTok.Text, nameTok.Span, type, initializer, SourceSpan.Combine(nameTok.Span, Previous.Span))
        {
            Visibility = visibility,
            IsStatic = isStatic,
            IsConst = isConst,
        };
    }

    protected EnumMemberDeclaration ParseEnumMember()
    {
        var nameTok = ExpectIdentifier("enum member name");
        Expression? value = null;
        if (Match(TokenKind.Equals))
            value = ParseExpression();
        return new EnumMemberDeclaration(nameTok.Text, nameTok.Span, value, SourceSpan.Combine(nameTok.Span, Previous.Span));
    }

    protected ImportDirective ParseImportDirective()
    {
        var start = ExpectKeyword("import");
        if (Current.Kind == TokenKind.String)
        {
            var targetTok = Advance();
            var target = targetTok.Value as string ?? "";
            string? library = null;
            if (Match(TokenKind.At))
            {
                var attrTok = ExpectIdentifier("attribute name");
                if (attrTok.Text != "link")
                    Error("VEY2007", $"Unknown import attribute '@{attrTok.Text}'. Only @link is supported.", attrTok.Span);
                Expect(TokenKind.LParen, "Expected '(' after @link");
                if (Current.Kind == TokenKind.String)
                {
                    library = Advance().Value as string;
                }
                else
                {
                    Error("VEY2008", "Expected a library name string in @link(\"...\").", Current.Span);
                }
                Expect(TokenKind.RParen, "Expected ')' after @link argument");
            }
            var span = SourceSpan.Combine(start.Span, Previous.Span);
            if (target.EndsWith(".vey", StringComparison.OrdinalIgnoreCase))
            {
                if (library is not null)
                    Error("VEY2006", $"Local file import '{target}' cannot use @link. Use @link only for native C headers.", span);
                return new ImportDirective(ImportKind.LocalFile, target, span);
            }
            if (library is null)
            {
                Error("VEY2006", $"Native header import '{target}' requires a library, for example: import \"{target}\" @link(\"library\").", span);
            }
            return new ImportDirective(ImportKind.NativeLibrary, target, span) { LibraryName = library };
        }

        if (Current.Kind != TokenKind.Identifier)
        {
            Error("VEY2009", $"Expected 'std', a .NET namespace, or a header path string after 'import', found '{Describe(Current)}'.", Current.Span);
            if (!AtEnd) Advance();
            return new ImportDirective(ImportKind.StandardLibrary, "std", SourceSpan.Combine(start.Span, Current.Span));
        }
        var name = ParseDottedName(out var nameSpan);
        var directiveSpan = SourceSpan.Combine(start.Span, nameSpan);
        string? alias = null;
        var aliasSpan = nameSpan;
        if (MatchKeyword("as"))
        {
            var aliasTok = ExpectIdentifier("import alias");
            alias = aliasTok.Text;
            aliasSpan = aliasTok.Span;
            directiveSpan = SourceSpan.Combine(start.Span, aliasSpan);
        }
        ImportDirective directive;
        if (name == "std" || name.StartsWith("std.", StringComparison.Ordinal))
            directive = new ImportDirective(ImportKind.StandardLibrary, name, directiveSpan);
        else
            directive = new ImportDirective(ImportKind.DotNetNamespace, name, directiveSpan);
        directive.Alias = alias;
        directive.AliasSpan = aliasSpan;
        return directive;
    }

    protected UsingDirective ParseUsingDirective()
    {
        var start = ExpectKeyword("using");
        var first = ParseDottedName(out var firstNameSpan);
        string target;
        string? alias = null;
        var targetSpan = firstNameSpan;
        var aliasSpan = firstNameSpan;
        if (Match(TokenKind.Equals))
        {
            // C#-style alias: using IO = System.IO
            alias = first;
            aliasSpan = firstNameSpan;
            target = ParseDottedName(out targetSpan);
        }
        else
        {
            target = first;
            if (MatchKeyword("as"))
            {
                var aliasTok = ExpectIdentifier("using alias");
                if (aliasTok.Text.Length > 0)
                {
                    alias = aliasTok.Text;
                    aliasSpan = aliasTok.Span;
                }
            }
        }
        if (alias is not null && (alias.Length == 0 || alias.Contains('.')))
        {
            Error("VEY2004", "Using alias must be a single identifier.", aliasSpan);
            alias = null;
        }
        var span = SourceSpan.Combine(start.Span, Previous.Span);
        var directive = new UsingDirective(target, targetSpan, span)
        {
            Alias = alias,
            AliasSpan = aliasSpan,
        };
        return directive;
    }

    // -----------------------------------------------------------------------
    // Parameters and types
    // -----------------------------------------------------------------------

    protected List<Parameter> ParseParameterList()
    {
        var parameters = new List<Parameter>();
        Expect(TokenKind.LParen, "Expected '(' before parameter list");
        SkipNewlines();
        while (!Check(TokenKind.RParen) && !AtEnd)
        {
            SkipNewlines();
            if (Check(TokenKind.RParen)) break;
            var parameterStart = Current.Span;
            var isVariadic = false;
            var usesParams = false;
            if (Current.Kind == TokenKind.Identifier && Current.Text == "params")
            {
                Advance();
                isVariadic = true;
                usesParams = true;
            }
            if (Match(TokenKind.Ellipsis)) isVariadic = true;
            var nameTok = ExpectIdentifier("parameter name");
            TypeNode? type = null;
            if (Match(TokenKind.Colon))
                type = ParseType();
            var parameter = new Parameter(nameTok.Text, nameTok.Span, type, type is null ? nameTok.Span : SourceSpan.Combine(nameTok.Span, type.Span))
            {
                IsVariadic = isVariadic,
                VariadicUsesParams = usesParams,
            };
            if (isVariadic)
                parameter.Span = SourceSpan.Combine(parameterStart, parameter.Span);
            parameters.Add(parameter);
            SkipNewlines();
            if (!Match(TokenKind.Comma)) break;
            SkipNewlines();
        }
        Expect(TokenKind.RParen, "Expected ')' after parameter list");
        return parameters;
    }

    protected string ParseDottedName(out SourceSpan span)
    {
        if (Current.Kind != TokenKind.Identifier)
        {
            Error("VEY2004", $"Expected a name, found '{Describe(Current)}'.", Current.Span);
            span = Current.Span;
            return "";
        }
        var first = Advance();
        var last = first;
        var sb = new StringBuilder(first.Text);
        while (Check(TokenKind.Dot) && Peek(1).Kind == TokenKind.Identifier)
        {
            Advance();
            last = Advance();
            sb.Append('.').Append(last.Text);
        }
        span = SourceSpan.Combine(first.Span, last.Span);
        return sb.ToString();
    }

    protected TypeNode ParseType()
    {
        if (Check(TokenKind.LParen))
        {
            var open = Advance();
            var parameterTypes = new List<TypeNode>();
            SkipNewlines();
            while (!Check(TokenKind.RParen) && !AtEnd)
            {
                parameterTypes.Add(ParseType());
                SkipNewlines();
                if (!Match(TokenKind.Comma)) break;
                SkipNewlines();
            }
            Expect(TokenKind.RParen, "Expected ')' in function type");
            Expect(TokenKind.Arrow, "Expected '->' in function type");
            var returnType = ParseType();
            return new FunctionTypeNode(parameterTypes, returnType, SourceSpan.Combine(open.Span, returnType.Span));
        }

        if (Current.Kind != TokenKind.Identifier)
        {
            Error("VEY2011", $"Expected a type, found '{Describe(Current)}'.", Current.Span);
            return new NamedTypeNode("<error>", Current.Span);
        }

        var name = ParseDottedName(out var nameSpan);
        TypeNode node = new NamedTypeNode(name, nameSpan);

        if ((name == "set" || name == "dict") && Check(TokenKind.LBracket) && !Check(TokenKind.RBracket, 1))
        {
            Advance();
            var inner = ParseType();
            var close = Expect(TokenKind.RBracket, "Expected ']' in collection type");
            var combined = SourceSpan.Combine(nameSpan, close.Span);
            node = name == "set" ? new SetTypeNode(inner, combined) : new DictTypeNode(inner, combined);
        }

        while (Check(TokenKind.LBracket))
        {
            Advance();
            if (Match(TokenKind.RBracket))
            {
                node = new ListTypeNode(node, SourceSpan.Combine(node.Span, Previous.Span));
            }
            else
            {
                var size = ParseExpression();
                var close = Expect(TokenKind.RBracket, "Expected ']' after fixed array size");
                node = new FixedArrayTypeNode(node, size, SourceSpan.Combine(node.Span, close.Span));
            }
        }
        return node;
    }

    // -----------------------------------------------------------------------
    // Profile-driven variable declaration templates
    // -----------------------------------------------------------------------

    protected VariableDeclarationStatement? TryParseVariableDeclaration()
    {
        if (Current.Kind != TokenKind.Identifier) return null;
        foreach (var template in Profile.AllVariableTemplates)
        {
            var savedPos = Pos;
            var savedDiagnostics = Diagnostics.Count;
            var statement = TryMatchVariableTemplate(template);
            if (statement is not null) return statement;
            Pos = savedPos;
            Diagnostics.Truncate(savedDiagnostics);
        }
        return null;
    }

    private VariableDeclarationStatement? TryMatchVariableTemplate(VariableTemplate template)
    {
        string? name = null;
        SourceSpan nameSpan = default;
        TypeNode? type = null;
        Expression? value = null;
        var hasWordLiteral = false;

        foreach (var part in template.Parts)
        {
            switch (part.Kind)
            {
                case TemplatePartKind.Word:
                    hasWordLiteral = true;
                    if (Current.Kind == TokenKind.Identifier && Current.Text == part.Text) Advance();
                    else return null;
                    break;
                case TemplatePartKind.Symbol:
                    if (Current.Kind != TokenKind.Identifier && Current.Kind != TokenKind.String && Current.Text == part.Text) Advance();
                    else return null;
                    break;
                case TemplatePartKind.Name:
                    if (!IsIdentifier(Current)) return null;
                    var nameTok = Advance();
                    name = nameTok.Text;
                    nameSpan = nameTok.Span;
                    break;
                case TemplatePartKind.RequiredType:
                    if (!Match(TokenKind.Colon)) return null;
                    type = ParseType();
                    if (type is NamedTypeNode { Name: "<error>" }) return null;
                    break;
                case TemplatePartKind.OptionalType:
                    if (Check(TokenKind.Colon))
                    {
                        Advance();
                        type = ParseType();
                        if (type is NamedTypeNode { Name: "<error>" }) return null;
                    }
                    break;
                case TemplatePartKind.Value:
                    if (IsStatementBoundaryToken()) return null;
                    value = ParseExpression();
                    if (value is null) return null;
                    break;
                case TemplatePartKind.Parameters:
                    return null;
            }
        }

        if (name is null) return null;
        if (!IsTemplateTerminator()) return null;

        var endSpan = Previous.Span;
        var isImplicit = !hasWordLiteral && type is null && !template.IsImmutable;
        var statement = new VariableDeclarationStatement(
            template.IsImmutable, isImplicit, name, nameSpan, type, value,
            SourceSpan.Combine(nameSpan, endSpan))
        {
            Keyword = template.LeadingKeyword,
        };
        return statement;
    }

    protected bool IsTemplateTerminator()
    {
        if (Current.Kind is TokenKind.Newline or TokenKind.Semicolon or TokenKind.RBrace or TokenKind.Dedent or TokenKind.EndOfFile)
            return true;
        if (Profile.BlockStyle == BlockStyle.Keyword && IsBlockBoundaryKeyword()) return true;
        if (Profile.BlockStyle == BlockStyle.Layout && (CheckKeyword("elif") || CheckKeyword("else"))) return true;
        return false;
    }

    // -----------------------------------------------------------------------
    // Expressions
    // -----------------------------------------------------------------------

    public Expression ParseExpression() => ParseAssignment();

    protected Expression ParseAssignment()
    {
        var left = ParseConditional();
        if (TryGetAssignmentOperator(Current, out var op))
        {
            var opToken = Advance();
            SkipNewlines();
            var value = ParseAssignment();
            return new AssignmentExpression(op, left, value, opToken.Span, SourceSpan.Combine(left.Span, value.Span));
        }
        return left;
    }

    private static bool TryGetAssignmentOperator(Token token, out AssignmentOperator op)
    {
        op = token.Kind switch
        {
            TokenKind.Equals => AssignmentOperator.Assign,
            TokenKind.PlusEquals => AssignmentOperator.AddAssign,
            TokenKind.MinusEquals => AssignmentOperator.SubtractAssign,
            TokenKind.StarEquals => AssignmentOperator.MultiplyAssign,
            TokenKind.SlashEquals => AssignmentOperator.DivideAssign,
            TokenKind.PercentEquals => AssignmentOperator.ModuloAssign,
            TokenKind.PowerEquals => AssignmentOperator.PowerAssign,
            TokenKind.AmpEquals => AssignmentOperator.BitAndAssign,
            TokenKind.PipeEquals => AssignmentOperator.BitOrAssign,
            TokenKind.CaretEquals => AssignmentOperator.XorAssign,
            TokenKind.LessLessEquals => AssignmentOperator.ShiftLeftAssign,
            TokenKind.GreaterGreaterEquals => AssignmentOperator.ShiftRightAssign,
            _ => (AssignmentOperator)(-1),
        };
        return (int)op >= 0;
    }

    protected Expression ParseConditional()
    {
        var condition = ParseRange();
        if (Match(TokenKind.Question))
        {
            SkipNewlines();
            var whenTrue = ParseExpression();
            SkipNewlines();
            Expect(TokenKind.Colon, "Expected ':' in conditional expression");
            SkipNewlines();
            var whenFalse = ParseConditional();
            return new ConditionalExpression(condition, whenTrue, whenFalse, SourceSpan.Combine(condition.Span, whenFalse.Span));
        }
        return condition;
    }

    protected Expression ParseRange()
    {
        var start = ParseBinary(1);
        if (Check(TokenKind.DotDot) || Check(TokenKind.Ellipsis) || Check(TokenKind.DotDotEquals)
            || (Current.Kind == TokenKind.Identifier && Current.Text == "until"))
        {
            var opToken = Advance();
            var inclusive = opToken.Kind == TokenKind.DotDotEquals;
            SkipNewlines();
            var end = ParseBinary(1);
            return new RangeExpression(start, end, inclusive, opToken.Text, SourceSpan.Combine(start.Span, end.Span));
        }
        return start;
    }

    protected Expression ParseBinary(int minPrecedence)
    {
        var left = ParseUnary();
        while (TryGetBinaryOperator(Current, out var op, out var precedence) && precedence >= minPrecedence)
        {
            var opToken = Advance();
            SkipNewlines();
            var right = ParseBinary(op == BinaryOperator.Power ? precedence : precedence + 1);
            left = new BinaryExpression(op, left, right, opToken.Span, SourceSpan.Combine(left.Span, right.Span));
        }
        return left;
    }

    protected bool TryGetBinaryOperator(Token token, out BinaryOperator op, out int precedence)
    {
        op = default;
        precedence = 0;

        if (token.Kind == TokenKind.PipePipe) { op = BinaryOperator.Or; precedence = 2; return true; }
        if (token.Kind == TokenKind.AmpAmp) { op = BinaryOperator.And; precedence = 3; return true; }
        if (token.Kind == TokenKind.QuestionQuestion) { op = BinaryOperator.NullCoalesce; precedence = 1; return true; }

        if (token.Kind == TokenKind.Identifier)
        {
            if (Profile.OperatorWord("or") is { } orWord && token.Text == orWord) { op = BinaryOperator.Or; precedence = 2; return true; }
            if (Profile.OperatorWord("and") is { } andWord && token.Text == andWord) { op = BinaryOperator.And; precedence = 3; return true; }
        }

        switch (token.Kind)
        {
            case TokenKind.Pipe: op = BinaryOperator.BitOr; precedence = 4; return true;
            case TokenKind.Caret: op = BinaryOperator.Xor; precedence = 5; return true;
            case TokenKind.Amp: op = BinaryOperator.BitAnd; precedence = 6; return true;
            case TokenKind.EqualEqual: op = BinaryOperator.Equal; precedence = 7; return true;
            case TokenKind.BangEquals: op = BinaryOperator.NotEqual; precedence = 7; return true;
            case TokenKind.Less: op = BinaryOperator.Less; precedence = 8; return true;
            case TokenKind.LessEqual: op = BinaryOperator.LessOrEqual; precedence = 8; return true;
            case TokenKind.Greater: op = BinaryOperator.Greater; precedence = 8; return true;
            case TokenKind.GreaterEqual: op = BinaryOperator.GreaterOrEqual; precedence = 8; return true;
            case TokenKind.LessLess: op = BinaryOperator.ShiftLeft; precedence = 9; return true;
            case TokenKind.GreaterGreater: op = BinaryOperator.ShiftRight; precedence = 9; return true;
            case TokenKind.Plus: op = BinaryOperator.Add; precedence = 10; return true;
            case TokenKind.Minus: op = BinaryOperator.Subtract; precedence = 10; return true;
            case TokenKind.Star: op = BinaryOperator.Multiply; precedence = 11; return true;
            case TokenKind.Slash: op = BinaryOperator.Divide; precedence = 11; return true;
            case TokenKind.Percent: op = BinaryOperator.Modulo; precedence = 11; return true;
            case TokenKind.Power: op = BinaryOperator.Power; precedence = 12; return true;
        }
        return false;
    }

    protected Expression ParseUnary()
    {
        if (Check(TokenKind.Minus))
        {
            var op = Advance();
            var operand = ParseBinary(12);
            return new UnaryExpression(UnaryOperator.Negate, operand, false, SourceSpan.Combine(op.Span, operand.Span));
        }
        if (Check(TokenKind.Plus))
        {
            var op = Advance();
            var operand = ParseBinary(12);
            return new UnaryExpression(UnaryOperator.Plus, operand, false, SourceSpan.Combine(op.Span, operand.Span));
        }
        if (Check(TokenKind.Bang))
        {
            var op = Advance();
            var operand = ParseBinary(12);
            return new UnaryExpression(UnaryOperator.Not, operand, false, SourceSpan.Combine(op.Span, operand.Span));
        }
        if (Check(TokenKind.Tilde))
        {
            var op = Advance();
            var operand = ParseBinary(12);
            return new UnaryExpression(UnaryOperator.BitwiseNot, operand, false, SourceSpan.Combine(op.Span, operand.Span));
        }
        if (Check(TokenKind.PlusPlus))
        {
            var op = Advance();
            var operand = ParseUnary();
            return new UnaryExpression(UnaryOperator.PreIncrement, operand, false, SourceSpan.Combine(op.Span, operand.Span));
        }
        if (Check(TokenKind.MinusMinus))
        {
            var op = Advance();
            var operand = ParseUnary();
            return new UnaryExpression(UnaryOperator.PreDecrement, operand, false, SourceSpan.Combine(op.Span, operand.Span));
        }
        if (Profile.OperatorWord("not") is { } notWord && Current.Kind == TokenKind.Identifier && Current.Text == notWord)
        {
            var op = Advance();
            var operand = ParseUnary();
            return new UnaryExpression(UnaryOperator.Not, operand, false, SourceSpan.Combine(op.Span, operand.Span));
        }
        return ParsePostfix();
    }

    protected Expression ParsePostfix()
    {
        var expr = ParsePrimary();
        while (true)
        {
            List<TypeNode>? typeArguments = null;
            if (Check(TokenKind.Less) && expr is IdentifierExpression or MemberAccessExpression && LooksLikeGenericCall())
            {
                Advance();
                typeArguments = new List<TypeNode>();
                SkipNewlines();
                while (!Check(TokenKind.Greater) && !AtEnd)
                {
                    typeArguments.Add(ParseType());
                    SkipNewlines();
                    if (!Match(TokenKind.Comma)) break;
                    SkipNewlines();
                }
                Expect(TokenKind.Greater, "Expected '>' after type arguments");
            }
            if (Check(TokenKind.LParen))
            {
                var args = ParseArguments(out var close);
                var call = new CallExpression(expr, SourceSpan.Combine(expr.Span, close.Span));
                if (typeArguments is not null) call.TypeArguments.AddRange(typeArguments);
                call.Arguments.AddRange(args);
                expr = call;
            }
            else if (Check(TokenKind.Dot))
            {
                Advance();
                Token nameTok;
                if (Current.Kind == TokenKind.Identifier)
                {
                    nameTok = Advance();
                }
                else
                {
                    Error("VEY2012", $"Expected a member name after '.', found '{Describe(Current)}'.", Current.Span);
                    nameTok = new Token(TokenKind.Identifier, "", Current.Span);
                }
                expr = new MemberAccessExpression(expr, nameTok.Text, nameTok.Span, SourceSpan.Combine(expr.Span, nameTok.Span));
            }
            else if (Check(TokenKind.LBracket))
            {
                Advance();
                var index = ParseExpression();
                var close = Expect(TokenKind.RBracket, "Expected ']' after index expression");
                expr = new IndexExpression(expr, index, SourceSpan.Combine(expr.Span, close.Span));
            }
            else if (Check(TokenKind.PlusPlus))
            {
                var op = Advance();
                expr = new UnaryExpression(UnaryOperator.PostIncrement, expr, true, SourceSpan.Combine(expr.Span, op.Span));
            }
            else if (Check(TokenKind.MinusMinus))
            {
                var op = Advance();
                expr = new UnaryExpression(UnaryOperator.PostDecrement, expr, true, SourceSpan.Combine(expr.Span, op.Span));
            }
            else
            {
                break;
            }
        }
        return expr;
    }

    private bool LooksLikeGenericCall()
    {
        var i = Pos;
        if (i >= Tokens.Count || Tokens[i].Kind != TokenKind.Less) return false;
        var depth = 0;
        for (; i < Tokens.Count; i++)
        {
            var kind = Tokens[i].Kind;
            if (kind == TokenKind.EndOfFile) return false;
            if (kind == TokenKind.Less) depth++;
            else if (kind == TokenKind.Greater)
            {
                depth--;
                if (depth == 0) return i + 1 < Tokens.Count && Tokens[i + 1].Kind == TokenKind.LParen;
            }
            else if (kind == TokenKind.GreaterGreater)
            {
                if (depth < 2) return false;
                depth -= 2;
                if (depth == 0) return i + 1 < Tokens.Count && Tokens[i + 1].Kind == TokenKind.LParen;
            }
            else if (kind is not (TokenKind.Identifier or TokenKind.Dot or TokenKind.Comma or TokenKind.LBracket
                or TokenKind.RBracket or TokenKind.Question or TokenKind.Colon))
            {
                return false;
            }
        }
        return false;
    }

    protected List<Expression> ParseArguments(out Token closeParen)
    {
        var args = new List<Expression>();
        Expect(TokenKind.LParen, "Expected '(' before arguments");
        SkipNewlines();
        while (!Check(TokenKind.RParen) && !AtEnd)
        {
            SkipNewlines();
            if (Check(TokenKind.RParen)) break;
            args.Add(ParseExpression());
            SkipNewlines();
            if (!Match(TokenKind.Comma)) break;
            SkipNewlines();
        }
        closeParen = Expect(TokenKind.RParen, "Expected ')' after arguments");
        return args;
    }

    protected Expression ParsePrimary()
    {
        var token = Current;

        switch (token.Kind)
        {
            case TokenKind.Number:
                Advance();
                return CreateNumberLiteral(token, negate: false);
            case TokenKind.String:
                Advance();
                return new LiteralExpression(token.Value as string ?? "", LiteralKind.String, token.Span) { RawText = token.Text };
            case TokenKind.Char:
                Advance();
                return new LiteralExpression(token.Value is char c ? c : '\0', LiteralKind.Char, token.Span) { RawText = token.Text };
            case TokenKind.InterpolatedString:
                Advance();
                return ParseInterpolatedString(token);
            case TokenKind.LParen:
                if (LooksLikeParenthesizedLambda()) return ParseLambda();
                Advance();
                SkipNewlines();
                var inner = ParseExpression();
                SkipNewlines();
                Expect(TokenKind.RParen, "Expected ')'");
                return inner;
            case TokenKind.LBracket:
                return ParseListLiteral();
            case TokenKind.LBrace:
                return ParseBraceLiteral();
            case TokenKind.Identifier:
                break;
            default:
                Error("VEY2013", $"Expected an expression, found '{Describe(token)}'.", token.Span);
                if (!AtEnd && !IsStatementBoundaryToken()) Advance();
                return new LiteralExpression(0L, LiteralKind.Int, token.Span) { RawText = "0" };
        }

        if (CheckKeyword("true"))
        {
            Advance();
            return new LiteralExpression(true, LiteralKind.Bool, token.Span) { RawText = token.Text };
        }
        if (CheckKeyword("false"))
        {
            Advance();
            return new LiteralExpression(false, LiteralKind.Bool, token.Span) { RawText = token.Text };
        }
        if (CheckKeyword("null"))
        {
            Advance();
            return new LiteralExpression(null, LiteralKind.Null, token.Span) { RawText = token.Text };
        }
        if (CheckKeyword("self"))
        {
            Advance();
            return new SelfExpression(token.Span);
        }
        if (CheckKeyword("super"))
        {
            Advance();
            return new SuperExpression(token.Span);
        }
        if (CheckKeyword("match"))
        {
            return ParseMatchExpression();
        }
        if (CheckKeyword("new"))
        {
            return ParseNewExpression();
        }

        if (IsIdentifier(token))
        {
            if (Peek(1).Kind == TokenKind.FatArrow)
            {
                Advance(); // name
                Advance(); // =>
                var lambda = new LambdaExpression(token.Span) { HasParentheses = false };
                lambda.Parameters.Add(new Parameter(token.Text, token.Span, null, token.Span));
                ParseLambdaBody(lambda);
                return lambda;
            }
            Advance();
            return new IdentifierExpression(token.Text, token.Span);
        }

        Advance();
        Error("VEY2014", $"Unexpected keyword '{token.Text}' in expression.", token.Span);
        return new IdentifierExpression(token.Text, token.Span);
    }

    protected Expression CreateNumberLiteral(Token token, bool negate)
    {
        var span = token.Span;
        if (token.Value is decimal m)
        {
            return new LiteralExpression(negate ? -m : m, LiteralKind.Decimal, span) { RawText = (negate ? "-" : "") + token.Text };
        }
        if (token.Value is double d)
        {
            return new LiteralExpression(negate ? -d : d, LiteralKind.Float, span) { RawText = (negate ? "-" : "") + token.Text };
        }
        var l = token.Value is long lv ? lv : 0L;
        return new LiteralExpression(negate ? -l : l, LiteralKind.Int, span) { RawText = (negate ? "-" : "") + token.Text };
    }

    protected NewExpression ParseNewExpression()
    {
        var kw = ExpectKeyword("new");
        var type = ParseType();
        var ne = new NewExpression(type, SourceSpan.Combine(kw.Span, type.Span));
        if (Check(TokenKind.LParen))
        {
            var args = ParseArguments(out var close);
            ne.Arguments.AddRange(args);
            ne.Span = SourceSpan.Combine(kw.Span, close.Span);
        }
        return ne;
    }

    protected MatchExpression ParseMatchExpression()
    {
        var kw = ExpectKeyword("match");
        var subject = ParseExpression();
        var match = new MatchExpression(subject, SourceSpan.Combine(kw.Span, subject.Span));
        ParseMatchTail(match);
        return match;
    }

    protected abstract void ParseMatchTail(MatchExpression match);

    protected InterpolatedStringExpression ParseInterpolatedString(Token token)
    {
        var expr = new InterpolatedStringExpression(token.Span);
        if (token.Value is InterpolatedStringValue value)
        {
            foreach (var part in value.Parts)
            {
                if (part.IsExpression)
                {
                    var embedded = ParseEmbeddedExpression(part.ExpressionSource!, part.ExpressionSpan);
                    expr.Parts.Add(new InterpolatedStringPart { Expression = embedded, Span = part.ExpressionSpan });
                }
                else
                {
                    expr.Parts.Add(new InterpolatedStringPart { Text = part.Text, Span = token.Span });
                }
            }
        }
        return expr;
    }

    protected Expression ParseEmbeddedExpression(string expressionSource, SourceSpan span)
    {
        var prefixLength = Math.Clamp(span.Start, 0, Source.Text.Length);
        var prefixChars = new char[prefixLength];
        for (var i = 0; i < prefixLength; i++)
        {
            var c = Source.Text[i];
            prefixChars[i] = c is '\n' or '\r' ? c : ' ';
        }
        var padded = new string(prefixChars) + expressionSource;
        var subSource = new SourceText(padded, Source.FilePath);
        var lex = Lexer.Lex(subSource, new LexerOptions { LayoutIndentation = false });
        Diagnostics.AddRange(lex.Diagnostics);
        var tokens = new List<Token>();
        foreach (var t in lex.Tokens)
        {
            if (t.Kind == TokenKind.EndOfFile || t.Start >= span.Start) tokens.Add(t);
        }
        var parser = new EmbeddedExpressionParser(subSource, Profile, tokens, Diagnostics);
        return parser.ParseEmbedded();
    }

    protected bool LooksLikeParenthesizedLambda()
    {
        var depth = 0;
        for (var i = Pos; i < Tokens.Count; i++)
        {
            var kind = Tokens[i].Kind;
            if (kind == TokenKind.LParen) depth++;
            else if (kind == TokenKind.RParen)
            {
                depth--;
                if (depth == 0)
                    return i + 1 < Tokens.Count && Tokens[i + 1].Kind == TokenKind.FatArrow;
            }
            else if (kind == TokenKind.EndOfFile)
            {
                return false;
            }
        }
        return false;
    }

    protected Expression ParseLambda()
    {
        var open = Expect(TokenKind.LParen, "Expected '('");
        var lambda = new LambdaExpression(open.Span) { HasParentheses = true };
        SkipNewlines();
        while (!Check(TokenKind.RParen) && !AtEnd)
        {
            SkipNewlines();
            if (Check(TokenKind.RParen)) break;
            var nameTok = ExpectIdentifier("lambda parameter name");
            TypeNode? type = null;
            if (Match(TokenKind.Colon)) type = ParseType();
            lambda.Parameters.Add(new Parameter(nameTok.Text, nameTok.Span, type, type is null ? nameTok.Span : SourceSpan.Combine(nameTok.Span, type.Span)));
            SkipNewlines();
            if (!Match(TokenKind.Comma)) break;
            SkipNewlines();
        }
        Expect(TokenKind.RParen, "Expected ')' after lambda parameters");
        Expect(TokenKind.FatArrow, "Expected '=>' after lambda parameters");
        ParseLambdaBody(lambda);
        return lambda;
    }

    protected virtual bool LambdaSupportsBlockBody => false;

    protected virtual BlockStatement ParseLambdaBlock() => throw new InvalidOperationException();

    protected void ParseLambdaBody(LambdaExpression lambda)
    {
        if (LambdaSupportsBlockBody && Check(TokenKind.LBrace))
        {
            lambda.BlockBody = ParseLambdaBlock();
            lambda.Span = SourceSpan.Combine(lambda.Span, lambda.BlockBody.Span);
        }
        else
        {
            lambda.ExpressionBody = ParseExpression();
            lambda.Span = SourceSpan.Combine(lambda.Span, lambda.ExpressionBody.Span);
        }
    }

    protected Expression ParseListLiteral()
    {
        var open = Expect(TokenKind.LBracket, "Expected '['");
        var list = new ListLiteralExpression(open.Span);
        SkipNewlines();
        while (!Check(TokenKind.RBracket) && !AtEnd)
        {
            SkipNewlines();
            if (Check(TokenKind.RBracket)) break;
            list.Elements.Add(ParseExpression());
            SkipNewlines();
            if (!Match(TokenKind.Comma)) break;
            SkipNewlines();
        }
        var close = Expect(TokenKind.RBracket, "Expected ']' after list literal");
        list.Span = SourceSpan.Combine(open.Span, close.Span);
        return list;
    }

    protected Expression ParseBraceLiteral()
    {
        var open = Expect(TokenKind.LBrace, "Expected '{'");
        SkipNewlines();
        if (Check(TokenKind.RBrace))
        {
            var emptyClose = Advance();
            return new DictLiteralExpression(SourceSpan.Combine(open.Span, emptyClose.Span));
        }

        var isDict = (Current.Kind == TokenKind.Identifier || Current.Kind == TokenKind.String) && Peek(1).Kind == TokenKind.Colon;
        if (isDict)
        {
            var dict = new DictLiteralExpression(open.Span);
            while (!Check(TokenKind.RBrace) && !AtEnd)
            {
                SkipNewlines();
                if (Check(TokenKind.RBrace)) break;
                var keyTok = Current;
                string key;
                if (keyTok.Kind == TokenKind.Identifier)
                {
                    key = keyTok.Text;
                    Advance();
                }
                else if (keyTok.Kind == TokenKind.String)
                {
                    key = keyTok.Value as string ?? "";
                    Advance();
                }
                else
                {
                    Error("VEY2020", $"Expected a dictionary key (identifier or string), found '{Describe(keyTok)}'.", keyTok.Span);
                    break;
                }
                if (!Match(TokenKind.Colon))
                {
                    Error("VEY2020", "Expected ':' after dictionary key.", Current.Span);
                    break;
                }
                SkipNewlines();
                var value = ParseExpression();
                dict.Entries.Add(new DictEntry { Key = key, KeySpan = keyTok.Span, Value = value, Span = SourceSpan.Combine(keyTok.Span, value.Span) });
                SkipNewlines();
                if (Match(TokenKind.Comma))
                {
                    SkipNewlines();
                    continue;
                }
                if (Check(TokenKind.RBrace)) break;
                Error("VEY2021", $"Expected ',' or '}}' after dictionary entry, found '{Describe(Current)}'.", Current.Span);
                break;
            }
            var close = Expect(TokenKind.RBrace, "Expected '}' after dictionary literal");
            dict.Span = SourceSpan.Combine(open.Span, close.Span);
            return dict;
        }

        var set = new SetLiteralExpression(open.Span);
        while (!Check(TokenKind.RBrace) && !AtEnd)
        {
            SkipNewlines();
            if (Check(TokenKind.RBrace)) break;
            set.Elements.Add(ParseExpression());
            SkipNewlines();
            if (Match(TokenKind.Comma))
            {
                SkipNewlines();
                continue;
            }
            if (Check(TokenKind.RBrace)) break;
            Error("VEY2022", $"Expected ',' or '}}' after set element, found '{Describe(Current)}'.", Current.Span);
            break;
        }
        var setClose = Expect(TokenKind.RBrace, "Expected '}' after set literal");
        set.Span = SourceSpan.Combine(open.Span, setClose.Span);
        return set;
    }

    // -----------------------------------------------------------------------
    // Patterns
    // -----------------------------------------------------------------------

    protected Pattern ParsePattern()
    {
        if (Current.Kind == TokenKind.Identifier && Current.Text == "_")
        {
            var t = Advance();
            return new WildcardPattern(t.Span);
        }

        if (Check(TokenKind.Minus) && Peek(1).Kind == TokenKind.Number)
        {
            var minusTok = Advance();
            var numTok = Advance();
            var literal = CreateNumberLiteral(numTok, negate: true);
            return new LiteralPattern(literal, SourceSpan.Combine(minusTok.Span, numTok.Span));
        }

        if (Current.Kind is TokenKind.Number or TokenKind.String or TokenKind.Char)
        {
            var lit = ParsePrimary();
            return new LiteralPattern(lit, lit.Span);
        }
        if (CheckKeyword("true") || CheckKeyword("false") || CheckKeyword("null"))
        {
            var lit = ParsePrimary();
            return new LiteralPattern(lit, lit.Span);
        }

        if (Current.Kind == TokenKind.Identifier)
        {
            var first = Advance();
            var last = first;
            var sb = new StringBuilder(first.Text);
            while (Check(TokenKind.Dot) && Peek(1).Kind == TokenKind.Identifier)
            {
                Advance();
                last = Advance();
                sb.Append('.').Append(last.Text);
            }
            var name = sb.ToString();
            if (Check(TokenKind.LParen))
            {
                Advance();
                var args = new List<Pattern>();
                SkipNewlines();
                while (!Check(TokenKind.RParen) && !AtEnd)
                {
                    SkipNewlines();
                    if (Check(TokenKind.RParen)) break;
                    args.Add(ParsePattern());
                    SkipNewlines();
                    if (!Match(TokenKind.Comma)) break;
                    SkipNewlines();
                }
                var close = Expect(TokenKind.RParen, "Expected ')' after pattern arguments");
                var ctor = new ConstructorPattern(name, first.Span, SourceSpan.Combine(first.Span, close.Span));
                ctor.Arguments.AddRange(args);
                return ctor;
            }
            return new NamePattern(name, first.Span, SourceSpan.Combine(first.Span, last.Span));
        }

        Error("VEY2030", $"Expected a pattern, found '{Describe(Current)}'.", Current.Span);
        if (!AtEnd && !IsStatementBoundaryToken() && !Check(TokenKind.FatArrow) && !Check(TokenKind.Colon) && !Check(TokenKind.RParen))
            Advance();
        return new WildcardPattern(Current.Span);
    }

    // -----------------------------------------------------------------------
    // Simple statements shared across frontends
    // -----------------------------------------------------------------------

    protected Statement ParseExpressionStatement()
    {
        var expr = ParseExpression();
        return new ExpressionStatement(expr, expr.Span);
    }

    protected ReturnStatement ParseReturnStatement()
    {
        var kw = ExpectKeyword("return");
        Expression? value = null;
        if (!IsStatementBoundaryToken())
            value = ParseExpression();
        return new ReturnStatement(value, value is null ? kw.Span : SourceSpan.Combine(kw.Span, value.Span));
    }

    protected ThrowStatement ParseThrowStatement()
    {
        var kw = ExpectKeyword("throw");
        if (IsStatementBoundaryToken())
        {
            Error("VEY2106", "Expected an expression after 'throw'.", Current.Span);
            return new ThrowStatement(new LiteralExpression(null, LiteralKind.Null, kw.Span), kw.Span);
        }
        var value = ParseExpression();
        return new ThrowStatement(value, SourceSpan.Combine(kw.Span, value.Span));
    }

    protected BreakStatement ParseBreakStatement()
    {
        var kw = ExpectKeyword("break");
        return new BreakStatement(kw.Span);
    }

    protected ContinueStatement ParseContinueStatement()
    {
        var kw = ExpectKeyword("continue");
        return new ContinueStatement(kw.Span);
    }

    protected void SkipToLineEnd()
    {
        while (!AtEnd && !Check(TokenKind.Newline) && !Check(TokenKind.Dedent)) Advance();
    }

    /// <summary>Parses <c>(Type name)</c> in a catch clause. The variable name is optional.</summary>
    protected (TypeNode? Type, string? VarName, SourceSpan VarSpan) ParseCatchHeaderParenthesized()
    {
        Expect(TokenKind.LParen, "Expected '(' before the catch clause");
        TypeNode? type = null;
        string? varName = null;
        SourceSpan varSpan = default;
        if (!Check(TokenKind.RParen))
        {
            var typeName = ParseDottedName(out var typeSpan);
            if (typeName.Length > 0) type = new NamedTypeNode(typeName, typeSpan);
            if (Current.Kind == TokenKind.Identifier && !Check(TokenKind.RParen))
            {
                if (CheckKeyword("as")) Advance();
                var v = Advance();
                varName = v.Text;
                varSpan = v.Span;
            }
        }
        Expect(TokenKind.RParen, "Expected ')' after the catch clause");
        return (type, varName, varSpan);
    }

    // -----------------------------------------------------------------------
    // Abstract statement and block hooks implemented by profile frontends
    // -----------------------------------------------------------------------

    public abstract Statement ParseStatement();
}

/// <summary>A minimal parser used for expressions embedded inside interpolated strings.</summary>
internal sealed class EmbeddedExpressionParser : ParserBase
{
    public EmbeddedExpressionParser(SourceText source, LanguageProfile profile, List<Token> tokens, DiagnosticBag diagnostics)
        : base(source, profile, tokens, diagnostics)
    {
    }

    public Expression ParseEmbedded()
    {
        var expr = ParseExpression();
        if (!AtEnd)
            Error("VEY2015", $"Unexpected '{Describe(Current)}' after interpolation expression.", Current.Span);
        return expr;
    }

    protected override void ParseFunctionBlockBody(FunctionDeclaration decl) => throw new NotSupportedException();
    protected override void ParseClassBody(ClassDeclaration decl) => throw new NotSupportedException();
    protected override void ParseStructBody(StructDeclaration decl) => throw new NotSupportedException();
    protected override void ParseEnumBody(EnumDeclaration decl) => throw new NotSupportedException();
    protected override void ParseMatchTail(MatchExpression match) => throw new NotSupportedException();
    public override Statement ParseStatement() => throw new NotSupportedException();
}
