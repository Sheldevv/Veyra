using Veyra.Core;
using Veyra.Core.Symbols;
using Veyra.Core.Syntax;
using Veyra.Core.Types;
using Veyra.Semantics;

namespace Veyra.LanguageServer;

public sealed class Occurrence
{
    public string Name { get; init; } = "";
    public SourceSpan Span { get; init; }
    public SourceSpan DeclSpan { get; init; }
    public Symbol? Symbol { get; init; }
    public bool IsDeclaration { get; init; }
    public string? NamespaceName { get; init; }
}

/// <summary>AST traversal, node lookup and semantic occurrence indexing built on the real compiler model.</summary>
public static class AstIndex
{
    public static List<SyntaxNode> Walk(SyntaxNode root)
    {
        var nodes = new List<SyntaxNode>();
        Visit(root, nodes);
        return nodes;
    }

    private static void Visit(SyntaxNode? node, List<SyntaxNode> nodes)
    {
        if (node is null) return;
        nodes.Add(node);
        switch (node)
        {
            case CompilationUnit unit:
                foreach (var i in unit.Imports) Visit(i, nodes);
                foreach (var u in unit.Usings) Visit(u, nodes);
                foreach (var d in unit.Declarations) Visit(d, nodes);
                foreach (var s in unit.TopLevelStatements) Visit(s, nodes);
                break;
            case NamespaceDeclaration ns:
                foreach (var d in ns.Declarations) Visit(d, nodes);
                break;
            case ClassDeclaration cls:
                foreach (var p in cls.PrimaryParameters) Visit(p, nodes);
                if (cls.BaseType is not null) Visit(cls.BaseType, nodes);
                foreach (var a in cls.BaseArguments) Visit(a, nodes);
                foreach (var f in cls.Fields) Visit(f, nodes);
                foreach (var m in cls.Methods) Visit(m, nodes);
                break;
            case StructDeclaration st:
                foreach (var f in st.Fields) Visit(f, nodes);
                foreach (var m in st.Methods) Visit(m, nodes);
                break;
            case EnumDeclaration en:
                if (en.UnderlyingType is not null) Visit(en.UnderlyingType, nodes);
                foreach (var m in en.Members) Visit(m, nodes);
                break;
            case EnumMemberDeclaration em:
                if (em.Value is not null) Visit(em.Value, nodes);
                break;
            case FunctionDeclaration fn:
                foreach (var p in fn.Parameters) Visit(p, nodes);
                if (fn.ReturnType is not null) Visit(fn.ReturnType, nodes);
                if (fn.BlockBody is not null) Visit(fn.BlockBody, nodes);
                if (fn.ExpressionBody is not null) Visit(fn.ExpressionBody, nodes);
                break;
            case FieldDeclaration field:
                if (field.Type is not null) Visit(field.Type, nodes);
                if (field.Initializer is not null) Visit(field.Initializer, nodes);
                break;
            case Parameter p:
                if (p.Type is not null) Visit(p.Type, nodes);
                break;
            case NamedTypeNode:
            case LiteralExpression:
            case IdentifierExpression:
            case SelfExpression:
            case SuperExpression:
            case WildcardPattern:
                break;
            case ListTypeNode lt: Visit(lt.ElementType, nodes); break;
            case FixedArrayTypeNode fa: Visit(fa.ElementType, nodes); Visit(fa.Size, nodes); break;
            case SetTypeNode setT: Visit(setT.ElementType, nodes); break;
            case DictTypeNode dictT: Visit(dictT.ValueType, nodes); break;
            case FunctionTypeNode ft:
                foreach (var p in ft.ParameterTypes) Visit(p, nodes);
                Visit(ft.ReturnType, nodes);
                break;
            case BlockStatement block:
                foreach (var s in block.Statements) Visit(s, nodes);
                break;
            case VariableDeclarationStatement varDecl:
                if (varDecl.Type is not null) Visit(varDecl.Type, nodes);
                if (varDecl.Initializer is not null) Visit(varDecl.Initializer, nodes);
                break;
            case ExpressionStatement es: Visit(es.Expression, nodes); break;
            case ReturnStatement ret: Visit(ret.Value, nodes); break;
            case IfStatement ifs:
                Visit(ifs.Condition, nodes); Visit(ifs.Then, nodes); Visit(ifs.Else, nodes);
                break;
            case WhileStatement wh: Visit(wh.Condition, nodes); Visit(wh.Body, nodes); break;
            case LoopStatement lp: Visit(lp.Body, nodes); break;
            case ForInStatement fi:
                if (fi.VariableType is not null) Visit(fi.VariableType, nodes);
                Visit(fi.Iterable, nodes); Visit(fi.Body, nodes);
                break;
            case SwitchStatement sw:
                Visit(sw.Subject, nodes);
                foreach (var c in sw.Cases) Visit(c, nodes);
                break;
            case SwitchCase sc:
                Visit(sc.Pattern, nodes);
                foreach (var s in sc.Statements) Visit(s, nodes);
                break;
            case TryStatement tr:
                Visit(tr.TryBlock, nodes);
                foreach (var c in tr.Catches) Visit(c, nodes);
                Visit(tr.FinallyBlock, nodes);
                break;
            case CatchClause cc:
                if (cc.Type is not null) Visit(cc.Type, nodes);
                Visit(cc.Body, nodes);
                break;
            case ThrowStatement ts: Visit(ts.Value, nodes); break;
            case LiteralPattern lp: Visit(lp.Literal, nodes); break;
            case ConstructorPattern cp:
                foreach (var a in cp.Arguments) Visit(a, nodes);
                break;
            case InterpolatedStringExpression interp:
                foreach (var part in interp.Parts)
                {
                    if (part.Expression is not null) Visit(part.Expression, nodes);
                }
                break;
            case UnaryExpression un: Visit(un.Operand, nodes); break;
            case BinaryExpression bin: Visit(bin.Left, nodes); Visit(bin.Right, nodes); break;
            case AssignmentExpression asg: Visit(asg.Target, nodes); Visit(asg.Value, nodes); break;
            case ConditionalExpression cond: Visit(cond.Condition, nodes); Visit(cond.WhenTrue, nodes); Visit(cond.WhenFalse, nodes); break;
            case CallExpression call:
                Visit(call.Callee, nodes);
                foreach (var a in call.Arguments) Visit(a, nodes);
                break;
            case MemberAccessExpression ma: Visit(ma.Target, nodes); break;
            case IndexExpression ix: Visit(ix.Target, nodes); Visit(ix.Index, nodes); break;
            case NewExpression nw:
                Visit(nw.Type, nodes);
                foreach (var a in nw.Arguments) Visit(a, nodes);
                break;
            case ListLiteralExpression ll:
                foreach (var e in ll.Elements) Visit(e, nodes);
                break;
            case SetLiteralExpression sl:
                foreach (var e in sl.Elements) Visit(e, nodes);
                break;
            case DictLiteralExpression dl:
                foreach (var e in dl.Entries) Visit(e.Value, nodes);
                break;
            case LambdaExpression lam:
                foreach (var p in lam.Parameters) Visit(p, nodes);
                Visit(lam.ExpressionBody, nodes); Visit(lam.BlockBody, nodes);
                break;
            case MatchExpression match:
                Visit(match.Subject, nodes);
                foreach (var arm in match.Arms) Visit(arm, nodes);
                break;
            case MatchArm arm:
                Visit(arm.Pattern, nodes); Visit(arm.Body, nodes);
                break;
        }
    }

    /// <summary>Returns the smallest syntax node that contains the offset in the given file.</summary>
    public static SyntaxNode? NodeAt(AnalysisSnapshot snapshot, string path, int offset)
    {
        foreach (var file in snapshot.Files)
        {
            if (!AnalysisSnapshot.PathsEqual(file, path)) continue;
            if (!snapshot.Parsed.TryGetValue(file, out var parsed)) continue;
            SyntaxNode? best = null;
            foreach (var node in Walk(parsed.Result.Unit))
            {
                if (node is CompilationUnit) continue;
                var span = node is MemberAccessExpression ma && offset >= ma.MemberSpan.Start && offset <= ma.MemberSpan.End
                    ? ma.MemberSpan
                    : node.Span;
                if (!AnalysisSnapshot.PathsEqual(span.FilePath, path)) continue;
                if (offset < span.Start || offset > span.End) continue;
                if (best is null || span.Length <= BestSpan(best, offset).Length)
                {
                    best = node;
                }
            }
            return best;
        }
        return null;
    }

    private static SourceSpan BestSpan(SyntaxNode node, int offset)
    {
        return node is MemberAccessExpression ma && offset >= ma.MemberSpan.Start && offset <= ma.MemberSpan.End
            ? ma.MemberSpan
            : node.Span;
    }

    // -----------------------------------------------------------------------
    // Semantic occurrences
    // -----------------------------------------------------------------------

    public static SourceSpan CanonicalDeclSpan(Symbol symbol) => symbol switch
    {
        VariableSymbol v when v.ParameterDeclaration is not null => v.ParameterDeclaration.NameSpan,
        VariableSymbol v when v.Declaration is not null => v.Declaration.NameSpan,
        ParameterSymbol p when p.Declaration is not null => p.Declaration.NameSpan,
        FunctionSymbol fn when fn.Declaration is not null => fn.Declaration.NameSpan,
        FieldSymbol f when f.Declaration is not null => f.Declaration.NameSpan,
        TypeSymbol t => t.NameSpan,
        EnumMemberSymbol e => e.Span,
        _ => symbol.Span,
    };

    public static string SymbolKeyFor(SourceSpan declSpan) => $"{AnalysisSnapshot.Normalize(declSpan.FilePath)}:{declSpan.Start}:{declSpan.Length}";

    public static List<Occurrence> BuildOccurrences(AnalysisSnapshot snapshot)
    {
        var result = new List<Occurrence>();
        var model = snapshot.Model;
        if (model is null) return result;
        foreach (var file in snapshot.Files)
        {
            if (!snapshot.Parsed.TryGetValue(file, out var parsed)) continue;
            foreach (var node in Walk(parsed.Result.Unit))
            {
                CollectOccurrence(node, snapshot, model, result);
            }
        }
        return result;
    }

    private static void AddSymbolOccurrence(List<Occurrence> list, Symbol? symbol, SourceSpan useSpan, bool isDeclaration = false)
    {
        if (symbol is null) return;
        if (string.IsNullOrEmpty(useSpan.FilePath)) return;
        list.Add(new Occurrence
        {
            Name = symbol.Name,
            Span = useSpan,
            DeclSpan = CanonicalDeclSpan(symbol),
            Symbol = symbol,
            IsDeclaration = isDeclaration,
        });
    }

    private static void AddTypeOccurrence(List<Occurrence> list, TypeSymbol? symbol, SourceSpan useSpan, bool isDeclaration = false)
    {
        if (symbol is null) return;
        list.Add(new Occurrence
        {
            Name = symbol.Name,
            Span = useSpan,
            DeclSpan = symbol.NameSpan,
            Symbol = symbol,
            IsDeclaration = isDeclaration,
        });
    }

    private static void CollectOccurrence(SyntaxNode node, AnalysisSnapshot snapshot, SemanticModel model, List<Occurrence> list)
    {
        switch (node)
        {
            case NamespaceDeclaration ns:
                list.Add(new Occurrence { Name = ns.Name, Span = ns.NameSpan, DeclSpan = ns.NameSpan, IsDeclaration = true, NamespaceName = ns.Name });
                break;
            case ClassDeclaration cls:
                if (model.Symbols.TryGetValue(cls, out var cs) && cs is TypeSymbol cts) AddTypeOccurrence(list, cts, cls.NameSpan, true);
                else if (model.Classes.FirstOrDefault(c => ReferenceEquals(c.Declaration, cls)) is { } c2) AddTypeOccurrence(list, c2, cls.NameSpan, true);
                break;
            case StructDeclaration st:
                if (model.Symbols.TryGetValue(st, out var ss) && ss is TypeSymbol sts) AddTypeOccurrence(list, sts, st.NameSpan, true);
                else if (model.Structs.FirstOrDefault(c => ReferenceEquals(c.Declaration, st)) is { } s2) AddTypeOccurrence(list, s2, st.NameSpan, true);
                break;
            case EnumDeclaration en:
                if (model.Symbols.TryGetValue(en, out var es) && es is TypeSymbol ets) AddTypeOccurrence(list, ets, en.NameSpan, true);
                else if (model.Enums.FirstOrDefault(c => ReferenceEquals(c.Declaration, en)) is { } e2) AddTypeOccurrence(list, e2, en.NameSpan, true);
                break;
            case EnumMemberDeclaration em:
                if (model.Symbols.TryGetValue(em, out var ems) && ems is EnumMemberSymbol emSymbol)
                    AddSymbolOccurrence(list, emSymbol, em.NameSpan, true);
                break;
            case FunctionDeclaration fn:
            {
                FunctionSymbol? symbol = model.Functions.FirstOrDefault(f => ReferenceEquals(f.Declaration, fn))
                    ?? model.Classes.SelectMany(c => c.Methods).FirstOrDefault(m => ReferenceEquals(m.Declaration, fn))
                    ?? model.Structs.SelectMany(s => s.Methods).FirstOrDefault(m => ReferenceEquals(m.Declaration, fn));
                if (symbol is not null) AddSymbolOccurrence(list, symbol, fn.NameSpan, true);
                foreach (var p in fn.Parameters)
                {
                    var parameter = symbol?.Parameters.FirstOrDefault(x => ReferenceEquals(x.Declaration, p));
                    if (parameter is not null) AddSymbolOccurrence(list, parameter, p.NameSpan, true);
                }
                break;
            }
            case FieldDeclaration field:
                if (model.Symbols.TryGetValue(field, out var fs) && fs is FieldSymbol fieldSymbol)
                    AddSymbolOccurrence(list, fieldSymbol, field.NameSpan, true);
                break;
            case Parameter p:
                if (model.Symbols.TryGetValue(p, out var ps) && ps is Symbol pSymbol)
                    AddSymbolOccurrence(list, pSymbol, p.NameSpan, true);
                break;
            case VariableDeclarationStatement decl:
                if (model.Declarations.TryGetValue(decl, out var vs) && vs is VariableSymbol varSymbol)
                    AddSymbolOccurrence(list, varSymbol, decl.NameSpan, true);
                else if (model.ImplicitAssignments.TryGetValue(decl, out var existing))
                    AddSymbolOccurrence(list, existing, decl.NameSpan, false);
                break;
            case ForInStatement forIn:
                if (model.Symbols.TryGetValue(forIn, out var fis) && fis is VariableSymbol fiSymbol)
                    AddSymbolOccurrence(list, fiSymbol, forIn.VariableSpan, true);
                break;
            case CatchClause clause:
                if (model.Symbols.TryGetValue(clause, out var catchSymbol) && catchSymbol is VariableSymbol catchVariable)
                    AddSymbolOccurrence(list, catchVariable, clause.VariableSpan, true);
                break;
            case IdentifierExpression id:
                if (model.Symbols.TryGetValue(id, out var idSymbol) && idSymbol is not TypeSymbol)
                    AddSymbolOccurrence(list, idSymbol, id.Span);
                break;
            case NamedTypeNode named:
            {
                var ts = ResolveTypeSymbol(model, named.Name, snapshot);
                if (ts is not null) AddTypeOccurrence(list, ts, named.Span);
                break;
            }
            case MemberAccessExpression member:
            {
                if (model.Symbols.TryGetValue(member, out var ms) && ms is Symbol mSymbol && ms is not TypeSymbol)
                {
                    AddSymbolOccurrence(list, mSymbol, member.MemberSpan);
                    break;
                }
                if (model.Members.TryGetValue(member, out var resolved))
                {
                    if (resolved.Field is not null) AddSymbolOccurrence(list, resolved.Field, member.MemberSpan);
                    else if (resolved.EnumMember is not null) AddSymbolOccurrence(list, resolved.EnumMember, member.MemberSpan);
                }
                break;
            }
            case CallExpression call:
            {
                if (call.Callee is IdentifierExpression idCallee && model.Calls.TryGetValue(call, out var idCall))
                {
                    if (idCall.Function is not null) AddSymbolOccurrence(list, idCall.Function, idCallee.Span);
                    else if (idCall.ConstructedType is not null) AddTypeOccurrence(list, idCall.ConstructedType, idCallee.Span);
                }
                else if (call.Callee is MemberAccessExpression memberCallee && model.Calls.TryGetValue(call, out var memberCall))
                {
                    if (memberCall.Function is not null) AddSymbolOccurrence(list, memberCall.Function, memberCallee.MemberSpan);
                    else if (memberCall.ConstructedType is not null) AddTypeOccurrence(list, memberCall.ConstructedType, memberCallee.MemberSpan);
                }
                break;
            }
            case NamePattern namePattern when snapshot.Parsed.Values.Any(p => p.Result.Unit == null):
                break;
            case NamePattern pattern:
                if (model.Patterns.TryGetValue(pattern, out var resolvedPattern))
                {
                    if (resolvedPattern.Binding is not null) AddSymbolOccurrence(list, resolvedPattern.Binding, pattern.NameSpan, true);
                    else if (resolvedPattern.EnumMember is not null) AddSymbolOccurrence(list, resolvedPattern.EnumMember, pattern.NameSpan);
                }
                break;
        }
    }

    public static TypeSymbol? ResolveTypeSymbol(SemanticModel model, string name, AnalysisSnapshot? snapshot = null)
    {
        if (string.IsNullOrEmpty(name)) return null;
        var lastDot = name.LastIndexOf('.');
        if (lastDot > 0)
        {
            var ns = name[..lastDot];
            var simple = name[(lastDot + 1)..];
            foreach (var t in AllTypes(model))
                if (t.Name == simple && t.Namespace == ns) return t;
            return null;
        }
        foreach (var t in AllTypes(model))
            if (t.Name == name && string.IsNullOrEmpty(t.Namespace)) return t;
        foreach (var t in AllTypes(model))
            if (t.Name == name) return t;
        return null;
    }

    private static IEnumerable<TypeSymbol> AllTypes(SemanticModel model)
    {
        foreach (var c in model.Classes) yield return c;
        foreach (var s in model.Structs) yield return s;
        foreach (var e in model.Enums) yield return e;
    }

    public static Occurrence? FindOccurrenceAt(List<Occurrence> occurrences, string path, int offset)
    {
        Occurrence? best = null;
        foreach (var o in occurrences)
        {
            if (!AnalysisSnapshot.PathsEqual(o.Span.FilePath, path)) continue;
            if (offset < o.Span.Start || offset > o.Span.End) continue;
            if (best is null || o.Span.Length < best.Span.Length) best = o;
        }
        return best;
    }

    public static string? DottedNameAt(SyntaxNode? node, int offset)
    {
        if (node is null) return null;
        var chain = new List<string>();
        SyntaxNode? current = node;
        switch (node)
        {
            case IdentifierExpression id: chain.Add(id.Name); break;
            case MemberAccessExpression ma: chain.Add(ma.MemberName); current = ma.Target; break;
            default: return null;
        }
        while (current is MemberAccessExpression m)
        {
            chain.Insert(0, m.MemberName);
            current = m.Target;
        }
        if (current is IdentifierExpression rootId) chain.Insert(0, rootId.Name);
        else if (current is not null) return null;
        return chain.Count == 0 ? null : string.Join(".", chain);
    }

    public static string? TextOfName(SyntaxNode node) => node switch
    {
        IdentifierExpression id => id.Name,
        MemberAccessExpression ma => ma.MemberName,
        NamePattern np => np.Name,
        NamedTypeNode nt => nt.Name,
        _ => null,
    };
}
