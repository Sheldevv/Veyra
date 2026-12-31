using Veyra.Core;
using Veyra.Core.Diagnostics;
using Veyra.Core.Syntax;
using Veyra.Profiles;

namespace Veyra.Parsing;

/// <summary>Parser frontend for keyword-delimited blocks (the Lua profile and derived keyword profiles).</summary>
public sealed class KeywordParser : ParserBase
{
    private static readonly string[] BlockEndRoles = { "end", "else", "elif", "catch", "finally", "case", "default" };

    public KeywordParser(SourceText source, LanguageProfile profile, List<Token> tokens, DiagnosticBag diagnostics)
        : base(source, profile, tokens, diagnostics)
    {
    }

    protected override bool IsBlockBoundaryKeyword()
    {
        foreach (var role in BlockEndRoles)
        {
            if (CheckKeyword(role)) return true;
        }
        return false;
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

    private BlockStatement ParseStatementsUntil(params string[] terminatorRoles)
    {
        var start = Current.Span;
        var block = new BlockStatement(start);
        while (!AtEnd)
        {
            SkipNewlinesAndSemicolons();
            if (AtEnd) break;
            var isTerminator = false;
            foreach (var role in terminatorRoles)
            {
                if (CheckKeyword(role))
                {
                    isTerminator = true;
                    break;
                }
            }
            if (isTerminator) break;

            var before = Pos;
            var stmt = ParseStatement();
            block.Statements.Add(stmt);
            if (Pos == before && !AtEnd) Advance();
            ExpectStatementSeparator();
            SkipNewlinesAndSemicolons();
        }
        block.Span = SourceSpan.Combine(start, Previous.Span);
        return block;
    }

    private IfStatement ParseIfStatement()
    {
        var kw = ExpectKeyword("if");
        var condition = ParseExpression();
        ExpectKeyword("then");
        var then = ParseStatementsUntil("elif", "else", "end");
        var stmt = new IfStatement(condition, then, null, SourceSpan.Combine(kw.Span, then.Span));
        var current = stmt;
        while (CheckKeyword("elif"))
        {
            var elifKw = Advance();
            var c2 = ParseExpression();
            ExpectKeyword("then");
            var b2 = ParseStatementsUntil("elif", "else", "end");
            var nested = new IfStatement(c2, b2, null, SourceSpan.Combine(elifKw.Span, b2.Span));
            current.Else = nested;
            current.Span = SourceSpan.Combine(current.Span, nested.Span);
            current = nested;
        }
        if (CheckKeyword("else"))
        {
            Advance();
            var eb = ParseStatementsUntil("end");
            current.Else = eb;
            current.Span = SourceSpan.Combine(current.Span, eb.Span);
        }
        var endTok = ExpectKeyword("end");
        stmt.Span = SourceSpan.Combine(kw.Span, endTok.Span);
        return stmt;
    }

    private WhileStatement ParseWhileStatement()
    {
        var kw = ExpectKeyword("while");
        var condition = ParseExpression();
        ExpectKeyword("do");
        var body = ParseStatementsUntil("end");
        var endTok = ExpectKeyword("end");
        return new WhileStatement(condition, body, SourceSpan.Combine(kw.Span, endTok.Span));
    }

    private LoopStatement ParseLoopStatement()
    {
        var kw = ExpectKeyword("loop");
        MatchKeyword("do");
        var body = ParseStatementsUntil("end");
        var endTok = ExpectKeyword("end");
        return new LoopStatement(body, SourceSpan.Combine(kw.Span, endTok.Span));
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
        ExpectKeyword("do");
        var body = ParseStatementsUntil("end");
        var endTok = ExpectKeyword("end");
        return new ForInStatement(variable.Text, variable.Span, variableType, iterable, body, SourceSpan.Combine(kw.Span, endTok.Span));
    }

    private SwitchStatement ParseSwitchStatement()
    {
        var kw = ExpectKeyword("switch");
        var subject = ParseExpression();
        var sw = new SwitchStatement(subject, kw.Span);
        SkipNewlinesAndSemicolons();
        while (!AtEnd && !CheckKeyword("end"))
        {
            SkipNewlinesAndSemicolons();
            if (CheckKeyword("end")) break;
            if (CheckKeyword("case"))
            {
                Advance();
                var pattern = ParsePattern();
                if (!Match(TokenKind.Colon) && !MatchKeyword("then"))
                    Error("VEY2128", "Expected ':' or 'then' after the case pattern.", Current.Span);
                var sc = new SwitchCase(pattern, pattern.Span);
                sc.Statements.AddRange(ParseCaseBody());
                sw.Cases.Add(sc);
            }
            else if (CheckKeyword("default"))
            {
                var defTok = Advance();
                if (!Match(TokenKind.Colon) && !MatchKeyword("then"))
                    Error("VEY2128", "Expected ':' or 'then' after 'default'.", Current.Span);
                if (sw.HasDefault) Error("VEY2112", "Duplicate 'default' case in switch.", defTok.Span);
                sw.HasDefault = true;
                var sc = new SwitchCase(null, defTok.Span);
                sc.Statements.AddRange(ParseCaseBody());
                sw.Cases.Add(sc);
            }
            else
            {
                Error("VEY2113", $"Expected 'case' or 'default' in switch, found '{Describe(Current)}'.", Current.Span);
                Advance();
            }
        }
        var endTok = ExpectKeyword("end");
        sw.Span = SourceSpan.Combine(kw.Span, endTok.Span);
        return sw;
    }

    private List<Statement> ParseCaseBody()
    {
        var statements = new List<Statement>();
        while (!AtEnd)
        {
            SkipNewlinesAndSemicolons();
            if (CheckKeyword("case") || CheckKeyword("default") || CheckKeyword("end")) break;
            var before = Pos;
            var stmt = ParseStatement();
            statements.Add(stmt);
            if (Pos == before && !AtEnd) Advance();
            ExpectStatementSeparator();
        }
        return statements;
    }

    private TryStatement ParseTryStatement()
    {
        var kw = ExpectKeyword("try");
        var tryBlock = ParseStatementsUntil("catch", "finally", "end");
        var stmt = new TryStatement(tryBlock, kw.Span);
        while (CheckKeyword("catch"))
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
            else if (!CheckKeyword("finally") && !CheckKeyword("end") && !Check(TokenKind.Newline) && !AtEnd)
            {
                var typeName = ParseDottedName(out var typeSpan);
                if (typeName.Length > 0) type = new NamedTypeNode(typeName, typeSpan);
                if (Current.Kind == TokenKind.Identifier && !IsBlockBoundaryKeyword() && !IsStatementBoundaryToken())
                {
                    var v = Advance();
                    varName = v.Text;
                    varSpan = v.Span;
                }
            }
            var body = ParseStatementsUntil("catch", "finally", "end");
            stmt.Catches.Add(new CatchClause(type, varName, varSpan, body, SourceSpan.Combine(catchKw.Span, body.Span)));
        }
        if (CheckKeyword("finally"))
        {
            Advance();
            stmt.FinallyBlock = ParseStatementsUntil("end");
        }
        if (stmt.Catches.Count == 0 && stmt.FinallyBlock is null)
            Error("VEY2114", "'try' needs at least one 'catch' or 'finally' clause.", kw.Span);
        var endTok = ExpectKeyword("end");
        stmt.Span = SourceSpan.Combine(kw.Span, endTok.Span);
        return stmt;
    }

    protected override void ParseMatchTail(MatchExpression match)
    {
        SkipNewlinesAndSemicolons();
        while (!AtEnd && !CheckKeyword("end"))
        {
            SkipNewlinesAndSemicolons();
            if (CheckKeyword("end")) break;
            var before = Pos;
            var pattern = ParsePattern();
            Expect(TokenKind.FatArrow, "Expected '=>' after the match pattern");
            var body = ParseExpression();
            match.Arms.Add(new MatchArm(pattern, body, SourceSpan.Combine(pattern.Span, body.Span)));
            if (Match(TokenKind.Comma))
            {
                SkipNewlinesAndSemicolons();
                continue;
            }
            if (Check(TokenKind.Newline))
            {
                SkipNewlinesAndSemicolons();
                continue;
            }
            if (CheckKeyword("end")) break;
            Error("VEY2126", $"Expected ',' or a newline after the match arm, found '{Describe(Current)}'.", Current.Span);
            if (Pos == before) Advance();
            SkipNewlinesAndSemicolons();
        }
        var endTok = ExpectKeyword("end");
        match.Span = SourceSpan.Combine(match.Span, endTok.Span);
    }

    protected override void ParseFunctionBlockBody(FunctionDeclaration decl)
    {
        decl.BlockBody = ParseStatementsUntil("end");
        ExpectKeyword("end");
    }

    protected override void ParseClassBody(ClassDeclaration decl)
    {
        ParseMembers(decl.Fields, decl.Methods, "class");
    }

    protected override void ParseStructBody(StructDeclaration decl)
    {
        ParseMembers(decl.Fields, decl.Methods, "struct");
    }

    private void ParseMembers(List<FieldDeclaration> fields, List<FunctionDeclaration> methods, string ownerKind)
    {
        SkipNewlinesAndSemicolons();
        while (!AtEnd && !CheckKeyword("end"))
        {
            SkipNewlinesAndSemicolons();
            if (CheckKeyword("end")) break;
            var before = Pos;
            var member = ParseClassMember();
            if (member is FunctionDeclaration f) methods.Add(f);
            else if (member is FieldDeclaration fd) fields.Add(fd);
            if (Pos == before && !AtEnd) Advance();
            ExpectStatementSeparator();
            SkipNewlinesAndSemicolons();
        }
        ExpectKeyword("end");
    }

    protected override void ParseEnumBody(EnumDeclaration decl)
    {
        SkipNewlinesAndSemicolons();
        while (!AtEnd && !CheckKeyword("end"))
        {
            SkipNewlinesAndSemicolons();
            if (CheckKeyword("end")) break;
            if (Match(TokenKind.Comma)) continue;
            var before = Pos;
            decl.Members.Add(ParseEnumMember());
            if (Pos == before && !AtEnd) Advance();
            Match(TokenKind.Comma);
            ExpectStatementSeparator();
            SkipNewlinesAndSemicolons();
        }
        ExpectKeyword("end");
    }
}
