using Veyra.Core;
using Veyra.Core.Diagnostics;
using Veyra.Core.Syntax;
using Veyra.Profiles;

namespace Veyra.Parsing;

/// <summary>Parser frontend for brace-delimited syntax (the Default profile and derived brace profiles).</summary>
public sealed class BraceParser : ParserBase
{
    public BraceParser(SourceText source, LanguageProfile profile, List<Token> tokens, DiagnosticBag diagnostics)
        : base(source, profile, tokens, diagnostics)
    {
    }

    protected override bool LambdaSupportsBlockBody => true;

    protected override BlockStatement ParseLambdaBlock() => ParseBlock();

    public override Statement ParseStatement()
    {
        if (Check(TokenKind.LBrace)) return ParseBlock();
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

    protected BlockStatement ParseBlock()
    {
        var open = Expect(TokenKind.LBrace, "Expected '{'");
        var block = new BlockStatement(open.Span);
        SkipNewlinesAndSemicolons();
        while (!Check(TokenKind.RBrace) && !AtEnd)
        {
            var before = Pos;
            var stmt = ParseStatement();
            block.Statements.Add(stmt);
            if (Pos == before && !AtEnd && !Check(TokenKind.RBrace)) Advance();
            ExpectStatementSeparator();
            SkipNewlinesAndSemicolons();
        }
        var close = Expect(TokenKind.RBrace, "Expected '}' to close the block");
        block.Span = SourceSpan.Combine(open.Span, close.Span);
        return block;
    }

    private Statement ParseBody()
    {
        if (Check(TokenKind.LBrace)) return ParseBlock();
        SkipNewlines();
        if (AtEnd || Check(TokenKind.RBrace)) return new BlockStatement(Current.Span);
        return ParseStatement();
    }

    private IfStatement ParseIfStatement()
    {
        var kw = ExpectKeyword("if");
        var condition = ParseExpression();
        var then = ParseBody();
        var stmt = new IfStatement(condition, then, null, SourceSpan.Combine(kw.Span, then.Span));
        if (CheckKeyword("else"))
        {
            Advance();
            Statement elseBody = CheckKeyword("if") ? ParseIfStatement() : ParseBody();
            stmt.Else = elseBody;
            stmt.Span = SourceSpan.Combine(kw.Span, elseBody.Span);
        }
        return stmt;
    }

    private WhileStatement ParseWhileStatement()
    {
        var kw = ExpectKeyword("while");
        var condition = ParseExpression();
        var body = ParseBody();
        return new WhileStatement(condition, body, SourceSpan.Combine(kw.Span, body.Span));
    }

    private LoopStatement ParseLoopStatement()
    {
        var kw = ExpectKeyword("loop");
        var body = ParseBody();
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
        var body = ParseBody();
        return new ForInStatement(variable.Text, variable.Span, variableType, iterable, body, SourceSpan.Combine(kw.Span, body.Span));
    }

    private SwitchStatement ParseSwitchStatement()
    {
        var kw = ExpectKeyword("switch");
        var subject = ParseExpression();
        var sw = new SwitchStatement(subject, kw.Span);
        Expect(TokenKind.LBrace, "Expected '{' after the switch subject");
        SkipNewlinesAndSemicolons();
        while (!Check(TokenKind.RBrace) && !AtEnd)
        {
            SkipNewlinesAndSemicolons();
            if (Check(TokenKind.RBrace)) break;
            if (MatchKeyword("case"))
            {
                var pattern = ParsePattern();
                Expect(TokenKind.Colon, "Expected ':' after the case pattern");
                var sc = new SwitchCase(pattern, pattern.Span);
                ParseCaseBody(sc);
                sw.Cases.Add(sc);
            }
            else if (MatchKeyword("default"))
            {
                var defTok = Previous;
                Expect(TokenKind.Colon, "Expected ':' after 'default'");
                if (sw.HasDefault) Error("VEY2112", "Duplicate 'default' case in switch.", defTok.Span);
                sw.HasDefault = true;
                var sc = new SwitchCase(null, defTok.Span);
                ParseCaseBody(sc);
                sw.Cases.Add(sc);
            }
            else
            {
                Error("VEY2113", $"Expected 'case' or 'default' in switch, found '{Describe(Current)}'.", Current.Span);
                Advance();
            }
        }
        var close = Expect(TokenKind.RBrace, "Expected '}' after switch");
        sw.Span = SourceSpan.Combine(kw.Span, close.Span);
        return sw;
    }

    private void ParseCaseBody(SwitchCase sc)
    {
        SkipNewlinesAndSemicolons();
        while (!AtEnd && !Check(TokenKind.RBrace) && !CheckKeyword("case") && !CheckKeyword("default"))
        {
            var before = Pos;
            var stmt = ParseStatement();
            sc.Statements.Add(stmt);
            if (Pos == before && !AtEnd && !Check(TokenKind.RBrace)) Advance();
            ExpectStatementSeparator();
            SkipNewlinesAndSemicolons();
        }
    }

    private TryStatement ParseTryStatement()
    {
        var kw = ExpectKeyword("try");
        var tryBlock = ParseBlockOrError("try");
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
            var body = ParseBlockOrError("catch");
            stmt.Catches.Add(new CatchClause(type, varName, varSpan, body, SourceSpan.Combine(catchKw.Span, body.Span)));
        }
        if (CheckKeyword("finally"))
        {
            Advance();
            stmt.FinallyBlock = ParseBlockOrError("finally");
        }
        if (stmt.Catches.Count == 0 && stmt.FinallyBlock is null)
            Error("VEY2114", "'try' needs at least one 'catch' or 'finally' clause.", kw.Span);
        stmt.Span = SourceSpan.Combine(kw.Span, Previous.Span);
        return stmt;
    }

    private BlockStatement ParseBlockOrError(string what)
    {
        if (Check(TokenKind.LBrace)) return ParseBlock();
        Error("VEY2117", $"Expected '{{' after '{what}'.", Current.Span);
        return new BlockStatement(Current.Span);
    }

    protected override void ParseMatchTail(MatchExpression match)
    {
        Expect(TokenKind.LBrace, "Expected '{' after the match subject");
        SkipNewlines();
        while (!Check(TokenKind.RBrace) && !AtEnd)
        {
            SkipNewlines();
            if (Check(TokenKind.RBrace)) break;
            var before = Pos;
            var pattern = ParsePattern();
            Expect(TokenKind.FatArrow, "Expected '=>' after the match pattern");
            var body = ParseExpression();
            match.Arms.Add(new MatchArm(pattern, body, SourceSpan.Combine(pattern.Span, body.Span)));
            if (Match(TokenKind.Comma))
            {
                SkipNewlines();
                continue;
            }
            if (Check(TokenKind.Newline))
            {
                SkipNewlines();
                continue;
            }
            if (Check(TokenKind.RBrace)) break;
            Error("VEY2115", $"Expected ',' or '}}' after the match arm, found '{Describe(Current)}'.", Current.Span);
            if (Pos == before) Advance();
            break;
        }
        var close = Expect(TokenKind.RBrace, "Expected '}' after the match arms");
        match.Span = SourceSpan.Combine(match.Span, close.Span);
    }

    protected override void ParseFunctionBlockBody(FunctionDeclaration decl)
    {
        if (Check(TokenKind.LBrace))
        {
            decl.BlockBody = ParseBlock();
            return;
        }
        Error("VEY2116", "Expected '=' or '{' for the function body.", Current.Span);
        decl.BlockBody = new BlockStatement(Current.Span);
    }

    protected override void ParseClassBody(ClassDeclaration decl)
    {
        Expect(TokenKind.LBrace, "Expected '{' before the class body");
        ParseMemberList(decl.Fields, decl.Methods, "class");
    }

    protected override void ParseStructBody(StructDeclaration decl)
    {
        Expect(TokenKind.LBrace, "Expected '{' before the struct body");
        ParseMemberList(decl.Fields, decl.Methods, "struct");
    }

    private void ParseMemberList(List<FieldDeclaration> fields, List<FunctionDeclaration> methods, string ownerKind)
    {
        SkipNewlinesAndSemicolons();
        while (!Check(TokenKind.RBrace) && !AtEnd)
        {
            SkipNewlinesAndSemicolons();
            if (Check(TokenKind.RBrace)) break;
            var before = Pos;
            var member = ParseClassMember();
            if (member is FunctionDeclaration f) methods.Add(f);
            else if (member is FieldDeclaration fd) fields.Add(fd);
            if (Pos == before && !AtEnd && !Check(TokenKind.RBrace)) Advance();
            ExpectStatementSeparator();
            SkipNewlinesAndSemicolons();
        }
        Expect(TokenKind.RBrace, $"Expected '}}' after the {ownerKind} body");
    }

    protected override void ParseEnumBody(EnumDeclaration decl)
    {
        Expect(TokenKind.LBrace, "Expected '{' before the enum body");
        SkipNewlinesAndSemicolons();
        while (!Check(TokenKind.RBrace) && !AtEnd)
        {
            SkipNewlinesAndSemicolons();
            if (Check(TokenKind.RBrace)) break;
            if (Match(TokenKind.Comma)) continue;
            var before = Pos;
            decl.Members.Add(ParseEnumMember());
            if (Pos == before && !AtEnd) Advance();
            if (!Match(TokenKind.Comma)) ExpectStatementSeparator();
            SkipNewlinesAndSemicolons();
        }
        Expect(TokenKind.RBrace, "Expected '}' after the enum body");
    }
}
