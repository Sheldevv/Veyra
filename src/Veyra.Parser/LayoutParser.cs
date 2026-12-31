using Veyra.Core;
using Veyra.Core.Diagnostics;
using Veyra.Core.Syntax;
using Veyra.Profiles;

namespace Veyra.Parsing;

/// <summary>Parser frontend for indentation-based syntax (the Python profile and derived layout profiles).</summary>
public sealed class LayoutParser : ParserBase
{
    public LayoutParser(SourceText source, LanguageProfile profile, List<Token> tokens, DiagnosticBag diagnostics)
        : base(source, profile, tokens, diagnostics)
    {
    }

    protected override bool IsBlockBoundaryKeyword() => CheckKeyword("elif") || CheckKeyword("else");

    protected override void ExpectStatementSeparator()
    {
        if (Previous.Kind == TokenKind.Dedent) return;
        base.ExpectStatementSeparator();
    }

    public override Statement ParseStatement()
    {
        if (CheckKeyword("if")) return ParseIfStatement();
        if (CheckKeyword("while")) return ParseWhileStatement();
        if (CheckKeyword("loop")) return ParseLoopStatement();
        if (CheckKeyword("for")) return ParseForStatement();
        if (CheckKeyword("switch")) return ParseSwitchStatement();
        if (CheckKeyword("try")) return ParseTryStatement();
        if (CheckKeyword("return")) return ParseReturnStatement();
        if (CheckKeyword("throw")) return ParseThrowStatement();
        if (CheckKeyword("break")) return ParseBreakStatement();
        if (CheckKeyword("continue")) return ParseContinueStatement();

        if (CheckKeyword("import") || CheckKeyword("using"))
        {
            var kw = Advance();
            var word = kw.Text == "using" ? "using" : "import";
            Error("VEY2110", $"'{word}' is only allowed at the top level.", kw.Span);
            SkipToLineEnd();
            return new BlockStatement(kw.Span);
        }

        if (IsDeclarationModifierAt() || CheckKeyword("function") || CheckKeyword("class") || CheckKeyword("struct") || CheckKeyword("enum") || CheckKeyword("override") || CheckKeyword("namespace"))
        {
            var kw = Current;
            Error("VEY2111", "Declarations are only allowed at the top level or in a class/struct body.", kw.Span);
            SkipToLineEnd();
            return new BlockStatement(kw.Span);
        }

        var declaration = TryParseVariableDeclaration();
        if (declaration is not null) return declaration;
        return ParseExpressionStatement();
    }

    /// <summary>Parses ':' followed by either an indented block or a single-line suite.</summary>
    protected BlockStatement ParseColonBlock()
    {
        var colon = Expect(TokenKind.Colon, "Expected ':' before the block");
        var block = new BlockStatement(colon.Span);

        if (!Check(TokenKind.Newline) && !Check(TokenKind.Dedent) && !AtEnd)
        {
            // Single-line suite: statements separated by ';' on the header line.
            while (!Check(TokenKind.Newline) && !Check(TokenKind.Dedent) && !AtEnd)
            {
                var before = Pos;
                var stmt = ParseStatement();
                block.Statements.Add(stmt);
                if (Pos == before && !AtEnd && !Check(TokenKind.Newline)) Advance();
                if (Match(TokenKind.Semicolon)) continue;
                break;
            }
            block.Span = SourceSpan.Combine(colon.Span, Previous.Span);
            return block;
        }

        SkipNewlines();
        if (!Check(TokenKind.Indent))
        {
            Error("VEY2120", "Expected an indented block after ':'.", Current.Span);
            block.Span = colon.Span;
            return block;
        }
        Advance(); // Indent
        SkipNewlines();
        while (!Check(TokenKind.Dedent) && !AtEnd)
        {
            var before = Pos;
            var stmt = ParseStatement();
            block.Statements.Add(stmt);
            if (Pos == before && !AtEnd && !Check(TokenKind.Dedent))
            {
                Error("VEY2127", $"Unexpected '{Describe(Current)}'.", Current.Span);
                Advance();
            }
            ExpectStatementSeparator();
            SkipNewlines();
        }
        if (Check(TokenKind.Dedent)) Advance();
        else Error("VEY2121", "Expected the end of the indented block.", Current.Span);
        block.Span = SourceSpan.Combine(colon.Span, Previous.Span);
        return block;
    }

    private IfStatement ParseIfStatement()
    {
        var kw = ExpectKeyword("if");
        var condition = ParseExpression();
        var then = ParseColonBlock();
        var stmt = new IfStatement(condition, then, null, SourceSpan.Combine(kw.Span, then.Span));
        var current = stmt;
        while (true)
        {
            var save = Pos;
            SkipNewlines();
            if (CheckKeyword("elif"))
            {
                var elifKw = Advance();
                var c2 = ParseExpression();
                var b2 = ParseColonBlock();
                var nested = new IfStatement(c2, b2, null, SourceSpan.Combine(elifKw.Span, b2.Span));
                current.Else = nested;
                current.Span = SourceSpan.Combine(current.Span, nested.Span);
                current = nested;
                continue;
            }
            if (CheckKeyword("else"))
            {
                Advance();
                var b = ParseColonBlock();
                current.Else = b;
                current.Span = SourceSpan.Combine(current.Span, b.Span);
                break;
            }
            Pos = save;
            break;
        }
        return stmt;
    }

    private WhileStatement ParseWhileStatement()
    {
        var kw = ExpectKeyword("while");
        var condition = ParseExpression();
        var body = ParseColonBlock();
        return new WhileStatement(condition, body, SourceSpan.Combine(kw.Span, body.Span));
    }

    private LoopStatement ParseLoopStatement()
    {
        var kw = ExpectKeyword("loop");
        var body = ParseColonBlock();
        return new LoopStatement(body, SourceSpan.Combine(kw.Span, body.Span));
    }

    private ForInStatement ParseForStatement()
    {
        var kw = ExpectKeyword("for");
        var parenthesized = Match(TokenKind.LParen);
        var variable = ExpectIdentifier("loop variable name");
        TypeNode? variableType = null;
        if (Match(TokenKind.Colon)) variableType = ParseType();
        ExpectKeyword("in");
        var iterable = ParseExpression();
        if (parenthesized) Expect(TokenKind.RParen, "Expected ')' after for-in header");
        var body = ParseColonBlock();
        return new ForInStatement(variable.Text, variable.Span, variableType, iterable, body, SourceSpan.Combine(kw.Span, body.Span));
    }

    private SwitchStatement ParseSwitchStatement()
    {
        var kw = ExpectKeyword("switch");
        var subject = ParseExpression();
        var sw = new SwitchStatement(subject, kw.Span);
        Expect(TokenKind.Colon, "Expected ':' after the switch subject");
        SkipNewlines();
        if (!Check(TokenKind.Indent))
        {
            Error("VEY2123", "Expected an indented list of switch cases.", Current.Span);
            return sw;
        }
        Advance();
        SkipNewlines();
        while (!Check(TokenKind.Dedent) && !AtEnd)
        {
            SkipNewlines();
            if (Check(TokenKind.Dedent)) break;
            if (MatchKeyword("case"))
            {
                var pattern = ParsePattern();
                Expect(TokenKind.Colon, "Expected ':' after the case pattern");
                var sc = new SwitchCase(pattern, pattern.Span);
                sc.Statements.AddRange(ParseCaseBody());
                sw.Cases.Add(sc);
            }
            else if (MatchKeyword("default"))
            {
                var defTok = Previous;
                Expect(TokenKind.Colon, "Expected ':' after 'default'");
                if (sw.HasDefault) Error("VEY2112", "Duplicate 'default' case in switch.", defTok.Span);
                sw.HasDefault = true;
                var sc = new SwitchCase(null, defTok.Span);
                sc.Statements.AddRange(ParseCaseBody());
                sw.Cases.Add(sc);
            }
            else
            {
                Error("VEY2113", $"Expected 'case' or 'default', found '{Describe(Current)}'.", Current.Span);
                Advance();
                SkipNewlines();
            }
        }
        if (Check(TokenKind.Dedent)) Advance();
        sw.Span = SourceSpan.Combine(kw.Span, Previous.Span);
        return sw;
    }

    private List<Statement> ParseCaseBody()
    {
        var statements = new List<Statement>();
        if (Check(TokenKind.Newline))
        {
            SkipNewlines();
            if (!Check(TokenKind.Indent))
            {
                Error("VEY2124", "Expected an indented block for the case body.", Current.Span);
                return statements;
            }
            Advance();
            SkipNewlines();
            while (!Check(TokenKind.Dedent) && !AtEnd)
            {
                var before = Pos;
                var stmt = ParseStatement();
                statements.Add(stmt);
                if (Pos == before && !AtEnd && !Check(TokenKind.Dedent)) Advance();
                ExpectStatementSeparator();
                SkipNewlines();
            }
            if (Check(TokenKind.Dedent)) Advance();
            return statements;
        }
        while (!Check(TokenKind.Newline) && !Check(TokenKind.Dedent) && !AtEnd)
        {
            var before = Pos;
            statements.Add(ParseStatement());
            if (Pos == before && !AtEnd) Advance();
            if (!Match(TokenKind.Semicolon)) break;
        }
        return statements;
    }

    private TryStatement ParseTryStatement()
    {
        var kw = ExpectKeyword("try");
        var tryBlock = ParseColonBlock();
        var stmt = new TryStatement(tryBlock, kw.Span);
        while (true)
        {
            var save = Pos;
            SkipNewlines();
            if (CheckKeyword("catch"))
            {
                var catchKw = Advance();
                TypeNode? type = null;
                string? varName = null;
                SourceSpan varSpan = default;
                if (Check(TokenKind.LParen))
                {
                    var header = ParseCatchHeaderParenthesized();
                    type = header.Type;
                    varName = header.VarName;
                    varSpan = header.VarSpan;
                }
                else if (!Check(TokenKind.Colon))
                {
                    var typeName = ParseDottedName(out var typeSpan);
                    if (typeName.Length > 0) type = new NamedTypeNode(typeName, typeSpan);
                    if (CheckWord("as") || CheckKeyword("as"))
                    {
                        Advance();
                        var v = ExpectIdentifier("exception variable name");
                        varName = v.Text;
                        varSpan = v.Span;
                    }
                }
                var body = ParseColonBlock();
                stmt.Catches.Add(new CatchClause(type, varName, varSpan, body, SourceSpan.Combine(catchKw.Span, body.Span)));
                continue;
            }
            if (CheckKeyword("finally"))
            {
                Advance();
                stmt.FinallyBlock = ParseColonBlock();
                break;
            }
            Pos = save;
            break;
        }
        if (stmt.Catches.Count == 0 && stmt.FinallyBlock is null)
            Error("VEY2114", "'try' needs at least one 'catch' or 'finally' clause.", kw.Span);
        stmt.Span = SourceSpan.Combine(kw.Span, Previous.Span);
        return stmt;
    }

    protected override void ParseMatchTail(MatchExpression match)
    {
        Expect(TokenKind.Colon, "Expected ':' after the match subject");
        SkipNewlines();
        if (!Check(TokenKind.Indent))
        {
            Error("VEY2125", "Expected indented match arms.", Current.Span);
            return;
        }
        Advance();
        SkipNewlines();
        while (!Check(TokenKind.Dedent) && !AtEnd)
        {
            SkipNewlines();
            if (Check(TokenKind.Dedent)) break;
            var before = Pos;
            var pattern = ParsePattern();
            Expect(TokenKind.FatArrow, "Expected '=>' after the match pattern");
            var body = ParseExpression();
            match.Arms.Add(new MatchArm(pattern, body, SourceSpan.Combine(pattern.Span, body.Span)));
            Match(TokenKind.Comma);
            if (Check(TokenKind.Newline)) SkipNewlines();
            else if (!Check(TokenKind.Dedent) && !AtEnd)
            {
                Error("VEY2126", $"Expected a newline or ',' after the match arm, found '{Describe(Current)}'.", Current.Span);
                if (Pos == before) Advance();
            }
        }
        if (Check(TokenKind.Dedent)) Advance();
        match.Span = SourceSpan.Combine(match.Span, Previous.Span);
    }

    protected override void ParseFunctionBlockBody(FunctionDeclaration decl)
    {
        if (Check(TokenKind.Colon))
        {
            decl.BlockBody = ParseColonBlock();
            return;
        }
        Error("VEY2122", "Expected ':' or '=' for the function body.", Current.Span);
        decl.BlockBody = new BlockStatement(Current.Span);
    }

    protected override void ParseClassBody(ClassDeclaration decl)
    {
        Expect(TokenKind.Colon, "Expected ':' before the class body");
        ParseIndentedMembers(decl.Fields, decl.Methods, "class");
    }

    protected override void ParseStructBody(StructDeclaration decl)
    {
        Expect(TokenKind.Colon, "Expected ':' before the struct body");
        ParseIndentedMembers(decl.Fields, decl.Methods, "struct");
    }

    private void ParseIndentedMembers(List<FieldDeclaration> fields, List<FunctionDeclaration> methods, string ownerKind)
    {
        SkipNewlines();
        if (!Check(TokenKind.Indent))
        {
            Error("VEY2120", $"Expected an indented {ownerKind} body.", Current.Span);
            return;
        }
        Advance();
        SkipNewlines();
        while (!Check(TokenKind.Dedent) && !AtEnd)
        {
            var before = Pos;
            var member = ParseClassMember();
            if (member is FunctionDeclaration f) methods.Add(f);
            else if (member is FieldDeclaration fd) fields.Add(fd);
            if (Pos == before && !AtEnd && !Check(TokenKind.Dedent)) Advance();
            ExpectStatementSeparator();
            SkipNewlines();
        }
        if (Check(TokenKind.Dedent)) Advance();
        else Error("VEY2121", $"Expected the end of the {ownerKind} body.", Current.Span);
    }

    protected override void ParseEnumBody(EnumDeclaration decl)
    {
        Expect(TokenKind.Colon, "Expected ':' before the enum body");
        SkipNewlines();
        if (!Check(TokenKind.Indent))
        {
            Error("VEY2120", "Expected an indented enum body.", Current.Span);
            return;
        }
        Advance();
        SkipNewlines();
        while (!Check(TokenKind.Dedent) && !AtEnd)
        {
            if (Match(TokenKind.Comma)) { SkipNewlines(); continue; }
            var before = Pos;
            decl.Members.Add(ParseEnumMember());
            if (Pos == before && !AtEnd && !Check(TokenKind.Dedent)) Advance();
            Match(TokenKind.Comma);
            ExpectStatementSeparator();
            SkipNewlines();
        }
        if (Check(TokenKind.Dedent)) Advance();
        else Error("VEY2121", "Expected the end of the enum body.", Current.Span);
    }
}
