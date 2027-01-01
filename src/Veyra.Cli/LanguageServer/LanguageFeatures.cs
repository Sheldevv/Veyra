using System.Text;
using System.Text.RegularExpressions;
using Veyra.Cli;
using Veyra.Core;
using Veyra.Core.Diagnostics;
using Veyra.Core.Symbols;
using Veyra.Core.Syntax;
using Veyra.Core.Types;
using Veyra.Lexing;
using Veyra.Profiles;
using Veyra.Parsing;
using Veyra.Semantics;

namespace Veyra.LanguageServer;

public sealed class CompletionItemDto
{
    public string Label { get; set; } = "";
    public int Kind { get; set; }
    public string? Detail { get; set; }
    public string? Documentation { get; set; }
    public string? SortText { get; set; }
    public string? InsertText { get; set; }
}

public sealed partial class LanguageFeatures
{
    private readonly VeyraWorkspace _workspace;
    private readonly object _occLock = new();
    private string _occKey = "";
    private List<Occurrence> _occurrences = new();

    private static readonly string[] Keywords =
    {
        "public", "private", "internal", "static", "const", "fn", "class", "struct", "enum", "extends", "override",
        "namespace", "import", "using", "as", "if", "else", "while", "for", "in", "loop", "break", "continue", "switch",
        "case", "default", "match", "try", "catch", "finally", "throw", "new", "self", "super", "return", "true",
        "false", "null",
    };

    private static readonly string[] KnownDotNetNamespaces =
    {
        "System", "System.IO", "System.Collections.Generic", "System.Linq", "System.Text", "System.Text.Json",
        "System.Numerics", "System.Threading", "System.Threading.Tasks", "System.Diagnostics", "System.Globalization",
    };

    /// <summary>Veyra-facing member names for each standard library module, used for completion.</summary>
    private static readonly Dictionary<string, string[]> StdModuleSymbols = new(StringComparer.Ordinal)
    {
        ["io"] = new[]
        {
            "readText", "writeText", "appendText", "readLines", "writeLines", "appendLines", "readBytes", "writeBytes",
            "appendBytes", "exists", "isFile", "isDirectory", "deleteFile", "deleteDirectory", "createDirectory",
            "listFiles", "listDirectory", "copyFile", "moveFile", "copyDirectory", "moveDirectory", "copyStream",
            "openRead", "openWrite", "openAppend", "combine", "getFileName", "getFileNameWithoutExtension",
            "getDirectoryName", "getExtension", "getFullPath", "currentDirectory", "setCurrentDirectory",
        },
        ["text"] = new[]
        {
            "trim", "trimStart", "trimEnd", "split", "splitWhitespace", "join", "startsWith", "endsWith", "contains",
            "replace", "indexOf", "lastIndexOf", "substring", "toUpper", "toLower", "capitalize", "repeat", "padLeft",
            "padRight", "format", "parseInt", "parseLong", "parseFloat", "tryParseInt", "tryParseFloat", "isDigit",
            "isLetter", "isWhitespace", "reverse",
        },
        ["collections"] = new[]
        {
            "range", "sort", "reverse", "distinct", "concat", "keys", "values", "union", "intersect", "except", "hasKey",
            "getOrDefault", "count", "stack", "stackPush", "stackPop", "stackPeek", "stackIsEmpty", "stackCount",
            "queue", "queueEnqueue", "queueDequeue", "queuePeek", "queueIsEmpty", "queueCount",
        },
        ["math"] = new[]
        {
            "abs", "acos", "asin", "atan", "atan2", "ceil", "clamp", "cos", "degrees", "exp", "floor", "inverseLerp",
            "lerp", "log", "log10", "log2", "mapRange", "max", "min", "pow", "radians", "random", "randomInt",
            "randomRange", "round", "seed", "sign", "sin", "sqrt", "tan", "pi", "e", "tau", "nan", "infinity",
        },
        ["time"] = new[]
        {
            "nowUtc", "nowLocal", "nowMillis", "nowSeconds", "monotonicMillis", "ticks", "sleep", "elapsedMillis",
            "elapsedSeconds", "formatMillis",
        },
        ["json"] = new[]
        {
            "parse", "stringify", "stringifyPretty", "get", "getString", "getInt", "getLong", "getDouble", "getBool",
            "hasKey",
        },
        ["env"] = new[]
        {
            "get", "getVariable", "has", "hasVariable", "tryGet", "tryGetVariable", "set", "setVariable", "unset",
            "unsetVariable", "currentDirectory", "setCurrentDirectory", "arguments", "machineName", "userName", "osVersion",
            "newLine", "processorCount", "processId", "platform",
        },
    };

    private static readonly string[] BuiltinTypes =
    {
        "int", "uint", "byte", "sbyte", "short", "ushort", "long", "ulong", "float", "double", "bool", "char",
        "string", "void", "dynamic",
    };

    private static readonly string[] StdFunctions =
    {
        "readLine", "readFile", "writeFile", "appendFile", "fileExists", "directoryExists", "deleteFile", "sqrt",
        "pow", "abs", "floor", "ceil", "round", "min", "max", "random", "now", "sleep", "exit", "panic", "assert",
        "parseInt", "parseFloat", "toString",
    };

    public LanguageFeatures(VeyraWorkspace workspace) => _workspace = workspace;

    public VeyraWorkspace Workspace => _workspace;

    // -----------------------------------------------------------------------
    // Snapshot helpers
    // -----------------------------------------------------------------------

    private string TextOf(AnalysisSnapshot snapshot, string path)
    {
        foreach (var file in snapshot.Files)
        {
            if (AnalysisSnapshot.PathsEqual(file, path) && snapshot.Parsed.TryGetValue(file, out var parsed))
                return parsed.Source.Text;
        }
        return "";
    }

    private static string? ActualPath(AnalysisSnapshot snapshot, string path)
    {
        foreach (var file in snapshot.Files)
            if (AnalysisSnapshot.PathsEqual(file, path)) return file;
        return null;
    }

    private List<Occurrence> Occurrences(AnalysisSnapshot snapshot)
    {
        lock (_occLock)
        {
            if (_occKey != snapshot.Key)
            {
                _occurrences = AstIndex.BuildOccurrences(snapshot);
                _occKey = snapshot.Key;
            }
            return _occurrences;
        }
    }

    private static LspRange RangeIn(AnalysisSnapshot snapshot, SourceSpan span)
    {
        foreach (var file in snapshot.Files)
        {
            if (AnalysisSnapshot.PathsEqual(file, span.FilePath) && snapshot.Parsed.TryGetValue(file, out var parsed))
                return new LineMap(parsed.Source.Text).RangeOf(span);
        }
        return new LspRange(new LspPosition(0, 0), new LspPosition(0, 0));
    }

    private static string FileUri(AnalysisSnapshot snapshot, string path)
    {
        var actual = ActualPath(snapshot, path) ?? path;
        return new Uri(actual).AbsoluteUri;
    }

    // -----------------------------------------------------------------------
    // Diagnostics
    // -----------------------------------------------------------------------

    public static object ToLspDiagnostic(Diagnostic diagnostic, LineMap map)
    {
        var span = diagnostic.Span;
        var range = map.RangeOf(span.Start, span.Length);
        var severity = diagnostic.Severity switch
        {
            Veyra.Core.Diagnostics.DiagnosticSeverity.Error => 1,
            Veyra.Core.Diagnostics.DiagnosticSeverity.Warning => 2,
            _ => 3,
        };
        return new
        {
            range,
            severity,
            code = diagnostic.Code,
            source = "veyra",
            message = diagnostic.Message,
        };
    }

    public List<object> DiagnosticsFor(string path)
    {
        var snapshot = _workspace.GetSnapshot(path);
        var actual = ActualPath(snapshot, path);
        var result = new List<object>();
        if (actual is null) return result;
        var text = TextOf(snapshot, actual);
        var map = new LineMap(text);
        foreach (var diagnostic in snapshot.DiagnosticsFor(actual))
        {
            // Skip cascaded diagnostics whose span is entirely outside this document.
            if (diagnostic.Span.Length > 0 && diagnostic.Span.Start + diagnostic.Span.Length > text.Length) continue;
            result.Add(ToLspDiagnostic(diagnostic, map));
        }
        foreach (var diagnostic in snapshot.ConfigurationDiagnostics)
        {
            result.Add(ToLspDiagnostic(diagnostic, new LineMap("")));
        }
        return result;
    }

    // -----------------------------------------------------------------------
    // Completion
    // -----------------------------------------------------------------------

    private static readonly Regex MemberAccessRegex = new(
        @"(?<recv>[A-Za-z_][A-Za-z0-9_]*(?:\s*\.\s*[A-Za-z_][A-Za-z0-9_]*)*)\s*\.\s*(?<prefix>[A-Za-z_][A-Za-z0-9_]*)?$",
        RegexOptions.Compiled);

    private static readonly Regex IdentifierPrefixRegex = new(@"(?<prefix>[A-Za-z_][A-Za-z0-9_]*)$", RegexOptions.Compiled);

    public object Complete(string path, int offset)
    {
        var snapshot = _workspace.GetSnapshot(path);
        var actual = ActualPath(snapshot, path);
        var text = actual is null ? "" : TextOf(snapshot, actual);
        if (offset < 0) offset = 0;
        if (offset > text.Length) offset = text.Length;
        var before = text[..offset];
        var lineStart = before.LastIndexOf('\n');
        var lineBefore = lineStart >= 0 ? before[(lineStart + 1)..] : before;
        var items = new List<CompletionItemDto>();

        var trimmedLine = lineBefore.TrimStart();
        if ((trimmedLine.StartsWith("using ", StringComparison.Ordinal) || trimmedLine.StartsWith("import ", StringComparison.Ordinal)) &&
            !trimmedLine.Contains('"'))
        {
            var directiveItems = UsingDirectiveCompletions(snapshot, trimmedLine);
            if (directiveItems is not null)
                return new { isIncomplete = false, items = Dedupe(directiveItems) };
        }

        var memberMatch = MemberAccessRegex.Match(lineBefore);
        if (memberMatch.Success)
        {
            var receiver = memberMatch.Groups["recv"].Value.Trim();
            var prefix = memberMatch.Groups["prefix"].Success ? memberMatch.Groups["prefix"].Value : "";
            if (receiver.EndsWith(".")) receiver = receiver.TrimEnd('.', ' ');
            items.AddRange(MemberCompletions(snapshot, actual ?? path, offset, receiver, prefix));
            return new { isIncomplete = false, items = Dedupe(items) };
        }

        var idMatch = IdentifierPrefixRegex.Match(lineBefore);
        var wordPrefix = idMatch.Success ? idMatch.Groups["prefix"].Value : "";
        var inStringOrComment = IsInCommentOrString(before);
        if (inStringOrComment) return new { isIncomplete = false, items = Array.Empty<CompletionItemDto>() };

        foreach (var keyword in Keywords)
        {
            items.Add(new CompletionItemDto { Label = keyword, Kind = 14, SortText = "4_" + keyword });
        }
        foreach (var type in BuiltinTypes)
        {
            items.Add(new CompletionItemDto { Label = type, Kind = 25, Detail = "built-in type", SortText = "3_" + type });
        }
        items.Add(new CompletionItemDto { Label = "print", Kind = 3, Detail = "print(...values)", SortText = "2_print" });

        var model = snapshot.Model;
        if (model is not null)
        {
            foreach (var fn in model.Functions)
            {
                items.Add(new CompletionItemDto
                {
                    Label = fn.Name,
                    Kind = fn.IsMethod ? 2 : 3,
                    Detail = Signature(fn),
                    SortText = "1_" + fn.Name,
                });
            }
            foreach (var cls in model.Classes)
                items.Add(new CompletionItemDto { Label = cls.Name, Kind = 7, Detail = $"class {cls.Name}" + (cls.Namespace is null ? "" : $" ({cls.Namespace})"), SortText = "1_" + cls.Name });
            foreach (var st in model.Structs)
                items.Add(new CompletionItemDto { Label = st.Name, Kind = 22, Detail = $"struct {st.Name}", SortText = "1_" + st.Name });
            foreach (var en in model.Enums)
                items.Add(new CompletionItemDto { Label = en.Name, Kind = 13, Detail = $"enum {en.Name}", SortText = "1_" + en.Name });
            foreach (var g in model.Globals)
                items.Add(new CompletionItemDto { Label = g.Name, Kind = 6, Detail = g.Type.DisplayName, SortText = "0_" + g.Name });
        }
        foreach (var ns in snapshot.DeclaredNamespaces)
            items.Add(new CompletionItemDto { Label = ns, Kind = 9, Detail = "namespace", SortText = "2_" + ns });
        foreach (var ns in snapshot.ImportedNamespaces)
            items.Add(new CompletionItemDto { Label = ns, Kind = 9, Detail = "imported namespace", SortText = "2_" + ns });
        if (model is not null) AddDotNetCompletionItems(snapshot, items);

        if (snapshot.UsesStd)
        {
            foreach (var std in StdFunctions)
                items.Add(new CompletionItemDto { Label = std, Kind = 3, Detail = "std function", SortText = "3_" + std });
        }
        if (model is not null)
        {
            foreach (var module in model.UsedStdModules)
            {
                if (StdModuleSymbols.TryGetValue(module, out var symbols))
                    AddStdModuleItems(items, module, symbols);
            }
        }

        // Members of the enclosing type (implicit self).
        if (actual is not null && EnclosingType(snapshot, actual, offset) is { } owner)
        {
            foreach (var field in AllInstanceFields(owner))
                items.Add(new CompletionItemDto { Label = field.Name, Kind = 5, Detail = field.Type.DisplayName, SortText = "0_" + field.Name });
            foreach (var method in AllInstanceMethods(owner))
                items.Add(new CompletionItemDto { Label = method.Name, Kind = 2, Detail = Signature(method), SortText = "0_" + method.Name });
        }

        // Local variables and parameters in the enclosing function.
        if (actual is not null)
        {
            foreach (var occ in Occurrences(snapshot).Where(o =>
                         AnalysisSnapshot.PathsEqual(o.Span.FilePath, actual) && o.Span.Start < offset && o.Symbol is VariableSymbol or ParameterSymbol))
            {
                var enclosing = EnclosingFunction(snapshot, actual, offset);
                if (enclosing is not null && (occ.Span.Start < enclosing.Span.Start || occ.Span.Start > enclosing.Span.End)) continue;
                if (occ.Symbol is VariableSymbol { IsGlobal: true }) continue;
                var type = occ.Symbol switch
                {
                    VariableSymbol v => v.Type.DisplayName,
                    ParameterSymbol p => p.Type.DisplayName,
                    _ => "",
                };
                items.Add(new CompletionItemDto { Label = occ.Name, Kind = occ.Symbol is ParameterSymbol ? 6 : 6, Detail = type, SortText = "0_" + occ.Name });
            }
        }

        // AST-based fallback for locals and parameters, so completion works while the function body has syntax errors.
        if (actual is not null && EnclosingFunction(snapshot, actual, offset) is { } enclosingFn && snapshot.Parsed.TryGetValue(actual, out var parsedFile))
        {
            foreach (var parameter in enclosingFn.Parameters)
            {
                if (parameter.NameSpan.Start >= offset) continue;
                items.Add(new CompletionItemDto { Label = parameter.Name, Kind = 6, Detail = TypeNodeText(parameter.Type), SortText = "0_" + parameter.Name });
            }
            foreach (var node in AstIndex.Walk(parsedFile.Result.Unit))
            {
                if (!AnalysisSnapshot.PathsEqual(node.Span.FilePath, actual)) continue;
                if (enclosingFn.BlockBody is not null && (node.Span.Start < enclosingFn.BlockBody.Span.Start || node.Span.End > enclosingFn.BlockBody.Span.End)) continue;
                switch (node)
                {
                    case VariableDeclarationStatement vd when vd.NameSpan.Start < offset:
                        items.Add(new CompletionItemDto { Label = vd.Name, Kind = 6, Detail = TypeNodeText(vd.Type), SortText = "0_" + vd.Name });
                        break;
                    case ForInStatement fi when fi.VariableSpan.Start < offset && fi.VariableSpan.Length > 0:
                        items.Add(new CompletionItemDto { Label = fi.VariableName, Kind = 6, Detail = TypeNodeText(fi.VariableType), SortText = "0_" + fi.VariableName });
                        break;
                    case CatchClause cc when cc.VariableName is not null && cc.VariableSpan.Start < offset && cc.VariableSpan.Length > 0:
                        items.Add(new CompletionItemDto { Label = cc.VariableName!, Kind = 6, Detail = TypeNodeText(cc.Type), SortText = "0_" + cc.VariableName });
                        break;
                }
            }
        }

        // Textual fallback for locals when an earlier syntax error prevents the parser from building the statement.
        if (actual is not null)
        {
            var scopeStart = EnclosingFunction(snapshot, actual, offset)?.BlockBody?.Span.Start ?? Math.Max(0, text.LastIndexOf("fn ", offset, StringComparison.Ordinal));
            if (scopeStart < 0) scopeStart = 0;
            if (scopeStart < offset)
            {
                var snippet = text[scopeStart..offset];
                foreach (Match m in Regex.Matches(snippet, @"(?m)^[ \t]*(?:const[ \t]+)?([A-Za-z_][A-Za-z0-9_]*)[ \t]*(?::[^=\n]+)?=(?!=)"))
                {
                    var localName = m.Groups[1].Value;
                    if (Keywords.Contains(localName)) continue;
                    items.Add(new CompletionItemDto { Label = localName, Kind = 6, SortText = "0_" + localName });
                }
            }
        }

        if (wordPrefix.Length > 0)
            items = items.Where(i => i.Label.StartsWith(wordPrefix, StringComparison.OrdinalIgnoreCase)).ToList();
        return new { isIncomplete = false, items = Dedupe(items) };
    }

    private static string TypeNodeText(TypeNode? type) => type switch
    {
        null => "",
        NamedTypeNode named => named.Name,
        ListTypeNode list => TypeNodeText(list.ElementType) + "[]",
        FixedArrayTypeNode array => TypeNodeText(array.ElementType) + "[...]",
        SetTypeNode set => "set[" + TypeNodeText(set.ElementType) + "]",
        DictTypeNode dict => "dict[" + TypeNodeText(dict.ValueType) + "]",
        FunctionTypeNode fn => "fn(...) -> " + TypeNodeText(fn.ReturnType),
        _ => "",
    };

    private static List<CompletionItemDto> Dedupe(List<CompletionItemDto> items)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<CompletionItemDto>();
        foreach (var item in items)
        {
            if (seen.Add(item.Label + "|" + item.Kind)) result.Add(item);
        }
        return result;
    }

    private List<CompletionItemDto> MemberCompletions(AnalysisSnapshot snapshot, string path, int offset, string receiver, string prefix)
    {
        var items = new List<CompletionItemDto>();
        var model = snapshot.Model;
        var lastSegment = receiver.Split('.').Last().Trim();
        TypeSymbol? owner = null;
        var staticAccess = false;

        if (receiver == "self" || receiver == "super")
        {
            owner = EnclosingType(snapshot, path, offset);
            if (receiver == "super" && owner is ClassSymbol sc) owner = sc.BaseClass;
        }
        else if (model is not null && ResolveTypeReceiver(snapshot, model, receiver) is { } typeReceiver)
        {
            owner = typeReceiver;
            staticAccess = true;
        }
        else if (TryExternalReceiverCompletions(snapshot, path, offset, receiver, prefix, items, out var externalResult))
        {
            return externalResult;
        }
        else if (model is not null)
        {
            var receiverType = ResolveReceiverTypeAt(snapshot, path, offset, receiver, lastSegment);
            if (receiverType is ClassType ct) owner = ct.Symbol;
            else if (receiverType is StructType st) owner = st.Symbol;
            else if (receiverType is EnumType et)
            {
                AddEnumMembers(items, et.Symbol);
                return Filter(items, prefix);
            }
            else if (receiverType is ExternalType external)
            {
                if (model.Metadata is { } resolver && resolver.FindTypeByCSharpName(external) is { } info)
                {
                    AddExternalMembers(items, resolver, info, staticOnly: false);
                    return Filter(items, prefix);
                }
                return Filter(items, prefix);
            }
        }

        if (owner is null)
        {
            // Fallback: look at AST declarations even when semantic analysis failed on incomplete code.
            owner = FindAstTypeByName(snapshot, lastSegment);
            staticAccess = true;
        }
        if (owner is null) return new List<CompletionItemDto>();

        if (staticAccess)
        {
            if (owner is EnumSymbol enumSymbol)
            {
                AddEnumMembers(items, enumSymbol);
                return Filter(items, prefix);
            }
            foreach (var field in owner.Fields.Where(f => f.IsStatic))
                items.Add(new CompletionItemDto { Label = field.Name, Kind = 5, Detail = $"static {field.Type.DisplayName}", SortText = "1_" + field.Name });
            foreach (var method in AllStaticMethods(owner))
                items.Add(new CompletionItemDto { Label = method.Name, Kind = 2, Detail = Signature(method), SortText = "1_" + method.Name });
            return Filter(items, prefix);
        }

        if (owner is EnumSymbol enumOwner)
        {
            AddEnumMembers(items, enumOwner);
            return Filter(items, prefix);
        }
        foreach (var field in AllInstanceFields(owner))
            items.Add(new CompletionItemDto { Label = field.Name, Kind = 5, Detail = field.Type.DisplayName, SortText = "1_" + field.Name });
        foreach (var method in AllInstanceMethods(owner))
            items.Add(new CompletionItemDto { Label = method.Name, Kind = 2, Detail = Signature(method), SortText = "1_" + method.Name });
        return Filter(items, prefix);
    }

    private static void AddStdModuleItems(List<CompletionItemDto> items, string module, IEnumerable<string> symbols)
    {
        foreach (var symbol in symbols)
            items.Add(new CompletionItemDto { Label = symbol, Kind = 3, Detail = $"std.{module}", SortText = "1_" + symbol });
    }

    private static List<CompletionItemDto> Filter(List<CompletionItemDto> items, string prefix) =>
        prefix.Length == 0 ? Dedupe(items) : Dedupe(items.Where(i => i.Label.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToList());

    private static void AddEnumMembers(List<CompletionItemDto> items, EnumSymbol symbol)
    {
        foreach (var member in symbol.Members)
            items.Add(new CompletionItemDto { Label = member.Name, Kind = 20, Detail = $"{symbol.Name}.{member.Name}", SortText = "1_" + member.Name });
    }

    private static IEnumerable<FieldSymbol> AllInstanceFields(TypeSymbol owner)
    {
        if (owner is ClassSymbol cls)
        {
            for (var current = cls; current is not null; current = current.BaseClass)
                foreach (var field in current.Fields.Where(f => !f.IsStatic)) yield return field;
        }
        else
        {
            foreach (var field in owner.Fields.Where(f => !f.IsStatic)) yield return field;
        }
    }

    private static IEnumerable<FunctionSymbol> AllInstanceMethods(TypeSymbol owner)
    {
        if (owner is ClassSymbol cls)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (var current = cls; current is not null; current = current.BaseClass)
            {
                foreach (var method in current.Methods.Where(m => !m.IsStatic))
                    if (seen.Add(method.Name + "/" + method.Parameters.Count)) yield return method;
            }
        }
        else
        {
            foreach (var method in owner.Methods.Where(m => !m.IsStatic)) yield return method;
        }
    }

    private static IEnumerable<FunctionSymbol> AllStaticMethods(TypeSymbol owner)
    {
        if (owner is ClassSymbol cls)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (var current = cls; current is not null; current = current.BaseClass)
            {
                foreach (var method in current.Methods.Where(m => m.IsStatic))
                    if (seen.Add(method.Name + "/" + method.Parameters.Count)) yield return method;
            }
        }
        else
        {
            foreach (var method in owner.Methods.Where(m => m.IsStatic)) yield return method;
        }
    }

    private static TypeSymbol? ResolveTypeReceiver(AnalysisSnapshot snapshot, SemanticModel model, string receiver)
    {
        if (receiver == "self" || receiver == "super") return null;
        var lastDot = receiver.LastIndexOf('.');
        if (lastDot > 0)
        {
            var ns = receiver[..lastDot];
            var simple = receiver[(lastDot + 1)..];
            foreach (var t in AllTypes(model))
                if (t.Name == simple && t.Namespace == ns) return t;
            return null;
        }
        if (receiver.Contains('.')) return null;
        // A simple name is a type receiver when it matches a declared type (and is not shadowed by a variable).
        foreach (var t in AllTypes(model))
            if (t.Name == receiver && string.IsNullOrEmpty(t.Namespace)) return t;
        return null;
    }

    private static IEnumerable<TypeSymbol> AllTypes(SemanticModel model)
    {
        foreach (var c in model.Classes) yield return c;
        foreach (var s in model.Structs) yield return s;
        foreach (var e in model.Enums) yield return e;
    }

    private static VeyraType? ReceiverTypeFromOccurrences(AnalysisSnapshot snapshot, string path, int offset, string receiverName)
    {
        var model = snapshot.Model;
        if (model is null) return null;
        // Look for the nearest preceding occurrence with this name in the same file.
        Occurrence? best = null;
        foreach (var occ in AstIndex.BuildOccurrences(snapshot).Where(o =>
                     o.Symbol is not null && o.Name == receiverName && AnalysisSnapshot.PathsEqual(o.Span.FilePath, path) && o.Span.End <= offset))
        {
            if (best is null || occ.Span.Start > best.Span.Start) best = occ;
        }
        if (best?.Symbol is null) return null;
        return best.Symbol switch
        {
            VariableSymbol v => v.Type,
            ParameterSymbol p => p.Type,
            FieldSymbol f => f.Type,
            FunctionSymbol fn => fn.ReturnType,
            _ => null,
        };
    }

    private static TypeSymbol? FindAstTypeByName(AnalysisSnapshot snapshot, string name)
    {
        var model = snapshot.Model;
        if (model is not null)
        {
            foreach (var t in AllTypes(model))
                if (t.Name == name) return t;
        }
        foreach (var decl in AllDeclarations(snapshot.Unit))
        {
            if (decl is ClassDeclaration c && c.Name == name) return null;
        }
        return null;
    }

    private static TypeSymbol? EnclosingType(AnalysisSnapshot snapshot, string path, int offset)
    {
        if (!snapshot.Parsed.TryGetValue(path, out var parsed)) return null;
        foreach (var node in AstIndex.Walk(parsed.Result.Unit))
        {
            if (!AnalysisSnapshot.PathsEqual(node.Span.FilePath, path)) continue;
            if (offset < node.Span.Start || offset > node.Span.End) continue;
            if (node is ClassDeclaration cls)
                return snapshot.Model?.Classes.FirstOrDefault(c => ReferenceEquals(c.Declaration, cls));
            if (node is StructDeclaration st)
                return snapshot.Model?.Structs.FirstOrDefault(s => ReferenceEquals(s.Declaration, st));
        }
        return null;
    }

    private static FunctionDeclaration? EnclosingFunction(AnalysisSnapshot snapshot, string path, int offset)
    {
        if (!snapshot.Parsed.TryGetValue(path, out var parsed)) return null;
        FunctionDeclaration? best = null;
        foreach (var node in AstIndex.Walk(parsed.Result.Unit))
        {
            if (node is not FunctionDeclaration fn) continue;
            if (!AnalysisSnapshot.PathsEqual(fn.Span.FilePath, path)) continue;
            if (offset < fn.Span.Start || offset > fn.Span.End) continue;
            if (best is null || fn.Span.Length < best.Span.Length) best = fn;
        }
        return best;
    }

    private static bool IsInCommentOrString(string before)
    {
        // Simple lexical check: an odd number of double quotes or being after // or inside /* */ on the last line.
        var lastNewline = before.LastIndexOf('\n');
        var line = lastNewline >= 0 ? before[(lastNewline + 1)..] : before;
        var slash = line.IndexOf("//", StringComparison.Ordinal);
        if (slash >= 0) return true;
        var quotes = 0;
        for (var i = 0; i < line.Length; i++)
        {
            if (line[i] == '"' && (i == 0 || line[i - 1] != '\\')) quotes++;
        }
        return quotes % 2 == 1;
    }

    // -----------------------------------------------------------------------
    // Hover
    // -----------------------------------------------------------------------

    public object? Hover(string path, int offset)
    {
        var snapshot = _workspace.GetSnapshot(path);
        var actual = ActualPath(snapshot, path);
        if (actual is null) return null;
        var occurrences = Occurrences(snapshot);
        var occurrence = AstIndex.FindOccurrenceAt(occurrences, actual, offset);
        if (occurrence is not null)
        {
            string? markdown = null;
            string? kind = null;
            if (occurrence.Symbol is not null)
            {
                markdown = DescribeSymbol(occurrence.Symbol);
                kind = DescribeSymbolKind(occurrence.Symbol);
            }
            else if (occurrence.NamespaceName is not null)
            {
                markdown = $"namespace {occurrence.NamespaceName}";
                kind = "namespace";
            }
            if (markdown is not null)
            {
                var value = "```veyra\n" + markdown + "\n```" + (kind is null ? "" : "\nKind: " + kind);
                return new
                {
                    contents = new { kind = "markdown", value },
                    range = RangeIn(snapshot, occurrence.Span),
                };
            }
        }
        var node = AstIndex.NodeAt(snapshot, actual, offset);
        if (node is null) return null;
        if (node is ImportDirective import)
        {
            var kind = import.Kind switch
            {
                ImportKind.LocalFile => "local file import",
                ImportKind.NativeLibrary => "native C import",
                ImportKind.StandardLibrary => "standard library import",
                _ => snapshot.DeclaredNamespaces.Contains(import.Target) ? "namespace import" : ".NET namespace import",
            };
            return new
            {
                contents = new { kind = "markdown", value = "```veyra\nimport " + import.Target + "\n```\n" + kind },
                range = RangeIn(snapshot, import.Span),
            };
        }
        var externalHover = DescribeExternalAt(snapshot, actual, offset);
        if (externalHover is not null)
        {
            return new
            {
                contents = new { kind = "markdown", value = externalHover.Value.Markdown },
                range = RangeIn(snapshot, externalHover.Value.Span),
            };
        }
        // Fallback: resolve identifier text against declarations.
        var name = node switch
        {
            IdentifierExpression id => id.Name,
            MemberAccessExpression ma => ma.MemberName,
            NamedTypeNode nt => nt.Name,
            NamePattern np => np.Name,
            _ => null,
        };
        if (name is null) return null;
        var description = DescribeByName(snapshot, name);
        if (description is null) return null;
        return new
        {
            contents = new { kind = "markdown", value = "```veyra\n" + description + "\n```" },
            range = RangeIn(snapshot, node is MemberAccessExpression m ? m.MemberSpan : node.Span),
        };
    }

    private static IEnumerable<Declaration> AllDeclarations(CompilationUnit unit) => AllDeclarations(unit.Declarations);

    private static IEnumerable<Declaration> AllDeclarations(IEnumerable<Declaration> declarations)
    {
        foreach (var decl in declarations)
        {
            yield return decl;
            if (decl is NamespaceDeclaration ns)
            {
                foreach (var inner in AllDeclarations(ns.Declarations)) yield return inner;
            }
        }
    }

    private string? DescribeByName(AnalysisSnapshot snapshot, string name)
    {
        var model = snapshot.Model;
        if (model is null) return null;
        var fn = model.Functions.FirstOrDefault(f => f.Name == name);
        if (fn is not null) return Signature(fn);
        var ts = AstIndex.ResolveTypeSymbol(model, name, snapshot);
        if (ts is not null) return DescribeSymbol(ts);
        var global = model.Globals.FirstOrDefault(g => g.Name == name);
        if (global is not null) return DescribeSymbol(global);
        return null;
    }

    public static string Signature(FunctionSymbol fn)
    {
        var parameters = string.Join(", ", fn.Parameters.Select(p => $"{p.Name}: {p.Type.DisplayName}"));
        var prefix = fn.IsMethod && fn.IsStatic ? "static " : fn.IsMethod ? "" : "";
        return $"{prefix}fn {fn.Name}({parameters}) -> {fn.ReturnType.DisplayName}";
    }

    public static string DescribeSymbol(Symbol symbol)
    {
        switch (symbol)
        {
            case FunctionSymbol fn:
                return Signature(fn);
            case FieldSymbol field:
            {
                var modifiers = (field.IsStatic ? "static " : "") + (field.IsConst ? "const " : "");
                return $"{modifiers}{field.Name}: {field.Type.DisplayName}";
            }
            case VariableSymbol variable:
            {
                var modifiers = (variable.IsConst ? "const " : "") + (variable.IsParameter || variable.ParameterDeclaration is not null ? "parameter " : "");
                return $"{modifiers}{variable.Name}: {variable.Type.DisplayName}";
            }
            case ParameterSymbol parameter:
                return $"{parameter.Name}: {parameter.Type.DisplayName}";
            case EnumMemberSymbol member:
                return $"{member.Owner.Name}.{member.Name} = {member.Value}";
            case ClassSymbol cls:
            {
                var sb = new StringBuilder();
                sb.Append($"class {cls.Name}");
                if (cls.ConstructorParameters.Count > 0)
                    sb.Append('(').Append(string.Join(", ", cls.ConstructorParameters.Select(p => $"{p.Name}: {p.Type.DisplayName}"))).Append(')');
                if (cls.BaseClass is not null) sb.Append($" extends {cls.BaseClass.Name}");
                foreach (var field in cls.Fields.Where(f => !f.IsConstructorParameter))
                    sb.Append('\n').Append(DescribeSymbol(field));
                foreach (var method in cls.Methods)
                    sb.Append('\n').Append(Signature(method));
                return sb.ToString();
            }
            case StructSymbol st:
            {
                var sb = new StringBuilder();
                sb.Append($"struct {st.Name}");
                foreach (var field in st.Fields.Where(f => !f.IsStatic))
                    sb.Append('\n').Append(DescribeSymbol(field));
                foreach (var method in st.Methods)
                    sb.Append('\n').Append(Signature(method));
                return sb.ToString();
            }
            case EnumSymbol en:
            {
                var sb = new StringBuilder();
                sb.Append($"enum {en.Name}");
                foreach (var member in en.Members)
                    sb.Append('\n').Append($"{member.Name} = {member.Value}");
                return sb.ToString();
            }
            case TypeSymbol type:
                return $"type {type.Name}";
            default:
                return $"{symbol.Name}";
        }
    }

    // -----------------------------------------------------------------------
    // Definition
    // -----------------------------------------------------------------------

    public object? Definition(string path, int offset)
    {
        var snapshot = _workspace.GetSnapshot(path);
        var actual = ActualPath(snapshot, path);
        if (actual is null) return null;
        var location = FindDefinition(snapshot, actual, offset);
        return location is null ? null : new[] { location };
    }

    private LspLocation? FindDefinition(AnalysisSnapshot snapshot, string actual, int offset)
    {
        var occurrences = Occurrences(snapshot);
        var occurrence = AstIndex.FindOccurrenceAt(occurrences, actual, offset);
        if (occurrence is not null && !string.IsNullOrEmpty(occurrence.DeclSpan.FilePath))
        {
            return new LspLocation(FileUri(snapshot, occurrence.DeclSpan.FilePath), RangeIn(snapshot, occurrence.DeclSpan));
        }
        var node = AstIndex.NodeAt(snapshot, actual, offset);
        if (node is ImportDirective import)
        {
            if (import.Kind == ImportKind.LocalFile)
            {
                var target = ResolveLocalImportPath(snapshot, actual, import.Target);
                if (target is not null)
                    return new LspLocation(new Uri(target).AbsoluteUri, new LspRange(new LspPosition(0, 0), new LspPosition(0, 0)));
            }
            if (import.Kind == ImportKind.DotNetNamespace)
            {
                var importDeclSpan = FindNamespaceDeclarationSpan(snapshot, import.Target);
                if (importDeclSpan is not null)
                    return new LspLocation(FileUri(snapshot, importDeclSpan.Value.FilePath), RangeIn(snapshot, importDeclSpan.Value));
            }
            return null;
        }
        // Qualified namespace or type usage: look at the dotted name around the cursor.
        if (node is IdentifierExpression or MemberAccessExpression)
        {
            var dotted = DottedNameFromNode(node, offset);
            if (dotted is not null)
            {
                foreach (var ns in snapshot.DeclaredNamespaces)
                {
                    if (dotted == ns || ns.EndsWith("." + dotted, StringComparison.Ordinal) || dotted.StartsWith(ns + ".", StringComparison.Ordinal) || ns.StartsWith(dotted + ".", StringComparison.Ordinal))
                    {
                        var namespaceSpan = FindNamespaceDeclarationSpan(snapshot, ns);
                        if (namespaceSpan is not null && (dotted == ns || dotted.Split('.').Length < ns.Split('.').Length && ns.StartsWith(dotted + ".", StringComparison.Ordinal)))
                            return new LspLocation(FileUri(snapshot, namespaceSpan.Value.FilePath), RangeIn(snapshot, namespaceSpan.Value));
                    }
                }
                if (AstIndex.ResolveTypeSymbol(snapshot.Model!, dotted, snapshot) is { } typeSymbol)
                    return new LspLocation(FileUri(snapshot, typeSymbol.NameSpan.FilePath), RangeIn(snapshot, typeSymbol.NameSpan));
            }
        }
        var name = node switch
        {
            IdentifierExpression id => id.Name,
            MemberAccessExpression ma => ma.MemberName,
            NamedTypeNode nt => nt.Name,
            NamePattern np => np.Name,
            _ => null,
        };
        if (name is null) return null;
        var symbol = FindDeclarationByName(snapshot, name, actual, offset);
        if (symbol is null) return null;
        var declSpan = AstIndex.CanonicalDeclSpan(symbol);
        if (string.IsNullOrEmpty(declSpan.FilePath)) return null;
        return new LspLocation(FileUri(snapshot, declSpan.FilePath), RangeIn(snapshot, declSpan));
    }

    private static string? DottedNameFromNode(SyntaxNode node, int offset)
    {
        if (node is IdentifierExpression id0) return id0.Name;
        if (node is MemberAccessExpression ma0)
        {
            var parts = new List<string> { ma0.MemberName };
            SyntaxNode? current = ma0.Target;
            while (current is MemberAccessExpression m)
            {
                parts.Insert(0, m.MemberName);
                current = m.Target;
            }
            if (current is IdentifierExpression root) parts.Insert(0, root.Name);
            else return null;
            return string.Join(".", parts);
        }
        return null;
    }

    private static SourceSpan? FindNamespaceDeclarationSpan(AnalysisSnapshot snapshot, string ns)
    {
        foreach (var decl in AllDeclarations(snapshot.Unit))
        {
            if (decl is NamespaceDeclaration nd && nd.Name == ns) return nd.NameSpan;
        }
        return null;
    }

    private static string? ResolveLocalImportPath(AnalysisSnapshot snapshot, string importingFile, string target)
    {
        var normalized = target.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar);
        var candidates = new List<string>();
        var dir = Path.GetDirectoryName(importingFile);
        if (!string.IsNullOrEmpty(dir)) candidates.Add(Path.GetFullPath(Path.Combine(dir!, normalized)));
        if (Path.IsPathRooted(normalized)) candidates.Add(Path.GetFullPath(normalized));
        if (snapshot.ProjectDirectory is { } project)
        {
            candidates.Add(Path.GetFullPath(Path.Combine(project, normalized)));
            if (snapshot.Manifest is not null)
            {
                foreach (var source in snapshot.Manifest.Sources)
                    candidates.Add(Path.GetFullPath(Path.Combine(project, source, normalized)));
            }
        }
        return candidates.FirstOrDefault(File.Exists);
    }

    private static Symbol? FindDeclarationByName(AnalysisSnapshot snapshot, string name, string actual, int offset)
    {
        var model = snapshot.Model;
        if (model is null) return null;
        // Prefer the innermost enclosing type member, then same-file declarations, then global declarations.
        var owner = EnclosingType(snapshot, actual, offset);
        if (owner is ClassSymbol cls)
        {
            var field = cls.FindField(name);
            if (field is not null) return field;
            var method = cls.Methods.FirstOrDefault(m => m.Name == name);
            if (method is not null) return method;
        }
        if (owner is StructSymbol st)
        {
            var field = st.FindField(name);
            if (field is not null) return field;
            var method = st.Methods.FirstOrDefault(m => m.Name == name);
            if (method is not null) return method;
        }
        var ts = AstIndex.ResolveTypeSymbol(model, name, snapshot);
        if (ts is not null) return ts;
        var fn = model.Functions.FirstOrDefault(f => f.Name == name);
        if (fn is not null) return fn;
        var global = model.Globals.FirstOrDefault(g => g.Name == name);
        if (global is not null) return global;
        return null;
    }

    // -----------------------------------------------------------------------
    // References and rename
    // -----------------------------------------------------------------------

    private sealed record TargetKey(string Kind, string Value, string Name, SourceSpan DeclSpan, Symbol? Symbol);

    private TargetKey? KeyAt(AnalysisSnapshot snapshot, string actual, int offset)
    {
        var occurrence = AstIndex.FindOccurrenceAt(Occurrences(snapshot), actual, offset);
        if (occurrence is null) return null;
        if (occurrence.Symbol is not null)
            return new TargetKey("symbol", AstIndex.SymbolKeyFor(occurrence.DeclSpan), occurrence.Name, occurrence.DeclSpan, occurrence.Symbol);
        if (occurrence.NamespaceName is not null && occurrence.DeclSpan.Length > 0)
            return new TargetKey("namespace", occurrence.NamespaceName, occurrence.Name, occurrence.DeclSpan, null);
        return null;
    }

    public object References(string path, int offset, bool includeDeclaration)
    {
        var snapshot = _workspace.GetSnapshot(path);
        var actual = ActualPath(snapshot, path);
        if (actual is null) return Array.Empty<object>();
        var key = KeyAt(snapshot, actual, offset);
        if (key is null) return Array.Empty<object>();
        var result = new List<LspLocation>();
        foreach (var occ in Occurrences(snapshot))
        {
            if (!Matches(key, occ)) continue;
            if (!includeDeclaration && occ.IsDeclaration && SameSpan(occ.Span, key.DeclSpan)) continue;
            result.Add(new LspLocation(FileUri(snapshot, occ.Span.FilePath), RangeIn(snapshot, occ.Span)));
        }
        return DedupeLocations(result);
    }

    private static bool SameSpan(SourceSpan a, SourceSpan b) =>
        AnalysisSnapshot.PathsEqual(a.FilePath, b.FilePath) && a.Start == b.Start && a.Length == b.Length;

    private static bool Matches(TargetKey key, Occurrence occ)
    {
        if (key.Kind == "namespace") return occ.NamespaceName == key.Value && occ.DeclSpan.Length > 0;
        if (occ.Symbol is null) return false;
        return AstIndex.SymbolKeyFor(occ.DeclSpan) == key.Value;
    }

    private static List<LspLocation> DedupeLocations(List<LspLocation> locations)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<LspLocation>();
        foreach (var loc in locations)
        {
            var id = $"{loc.Uri}:{loc.Range.Start.Line}:{loc.Range.Start.Character}:{loc.Range.End.Line}:{loc.Range.End.Character}";
            if (seen.Add(id)) result.Add(loc);
        }
        return result;
    }

    private static readonly Regex IdentifierRegex = new(@"^[A-Za-z_][A-Za-z0-9_]*$", RegexOptions.Compiled);

    public object? PrepareRename(string path, int offset)
    {
        var snapshot = _workspace.GetSnapshot(path);
        var actual = ActualPath(snapshot, path);
        if (actual is null) return null;
        var key = KeyAt(snapshot, actual, offset);
        if (key is null) return null;
        var occurrence = AstIndex.FindOccurrenceAt(Occurrences(snapshot), actual, offset);
        if (occurrence is null) return null;
        return new { range = RangeIn(snapshot, occurrence.Span), placeholder = key.Name };
    }

    public object? Rename(string path, int offset, string newName)
    {
        if (string.IsNullOrEmpty(newName) || !IdentifierRegex.IsMatch(newName) || Keywords.Contains(newName))
            return null;
        var snapshot = _workspace.GetSnapshot(path);
        var actual = ActualPath(snapshot, path);
        if (actual is null) return null;
        var key = KeyAt(snapshot, actual, offset);
        if (key is null) return null;
        var editsByUri = new Dictionary<string, List<LspTextEdit>>(StringComparer.Ordinal);
        foreach (var occ in Occurrences(snapshot))
        {
            if (!Matches(key, occ)) continue;
            var uri = FileUri(snapshot, occ.Span.FilePath);
            if (!editsByUri.TryGetValue(uri, out var list))
            {
                list = new List<LspTextEdit>();
                editsByUri[uri] = list;
            }
            list.Add(new LspTextEdit(RangeIn(snapshot, occ.Span), newName));
        }
        if (editsByUri.Count == 0) return null;
        var changes = new Dictionary<string, object>(StringComparer.Ordinal);
        foreach (var pair in editsByUri)
        {
            // Deduplicate identical edits and order from the end of the file to the start.
            var distinct = pair.Value
                .GroupBy(e => $"{e.Range.Start.Line}:{e.Range.Start.Character}:{e.Range.End.Line}:{e.Range.End.Character}")
                .Select(g => g.First())
                .OrderByDescending(e => e.Range.Start.Line).ThenByDescending(e => e.Range.Start.Character)
                .ToList();
            changes[pair.Key] = distinct;
        }
        return new { changes };
    }

    // -----------------------------------------------------------------------
    // Signature help
    // -----------------------------------------------------------------------

    public object? SignatureHelp(string path, int offset)
    {
        var snapshot = _workspace.GetSnapshot(path);
        var actual = ActualPath(snapshot, path);
        if (actual is null) return null;
        var text = TextOf(snapshot, actual);
        if (offset > text.Length) offset = text.Length;
        var map = new LineMap(text);
        var node = AstIndex.NodeAt(snapshot, actual, offset);
        if (node is null) return null;
        var call = node as CallExpression ?? AstIndex.Walk(node).OfType<CallExpression>()
            .Where(c => AnalysisSnapshot.PathsEqual(c.Span.FilePath, actual) && offset >= c.Span.Start && offset <= c.Span.End)
            .OrderBy(c => c.Span.Length).FirstOrDefault();
        if (call is null)
        {
            // Incomplete call: find the smallest enclosing AST node and scan backwards for the callee text.
            var prefix = text[..offset];
            var open = FindLastOpenParen(prefix);
            if (open < 0) return null;
            var head = prefix[..open].TrimEnd();
            var match = Regex.Match(head, @"(?<callee>[A-Za-z_][A-Za-z0-9_.]*)$");
            if (!match.Success) return null;
            var callee = match.Groups["callee"].Value;
            var dot = callee.LastIndexOf('.');
            var lastSegment = dot >= 0 ? callee[(dot + 1)..] : callee;
            var activeIncomplete = CountTopLevelCommas(prefix[(open + 1)..]);
            return BuildSignatureHelp(snapshot, actual, offset, lastSegment, activeIncomplete, callee);
        }
        var openParen = FindOpenParenForCall(text, call);
        if (openParen < 0) return null;
        var active = CountTopLevelCommas(text[(openParen + 1)..Math.Clamp(offset, openParen + 1, text.Length)]);
        var calleeName = call.Callee switch
        {
            IdentifierExpression id => id.Name,
            MemberAccessExpression ma => ma.MemberName,
            _ => null,
        };
        if (calleeName is null) return null;
        return BuildSignatureHelp(snapshot, actual, offset, calleeName, active, call.Callee.Span.FilePath == actual ? text[call.Callee.Span.Start..Math.Min(text.Length, call.Callee.Span.End)] : calleeName);
    }

    private object? BuildSignatureHelp(AnalysisSnapshot snapshot, string actual, int offset, string name, int activeParameter, string calleeText)
    {
        var parameters = new List<string>();
        string label;
        var model = snapshot.Model;
        FunctionSymbol? fn = null;
        ClassSymbol? cls = null;
        StructSymbol? st = null;
        EnumSymbol? en = null;
        if (model is not null)
        {
            var dot = calleeText.LastIndexOf('.');
            if (dot > 0 && !calleeText.Contains('('))
            {
                var receiver = calleeText[..dot].Trim();
                var owner = ResolveTypeReceiver(snapshot, model, receiver);
                if (owner is ClassSymbol c) fn = AllStaticMethods(c).FirstOrDefault(m => m.Name == name);
                else if (owner is StructSymbol s) fn = AllStaticMethods(s).FirstOrDefault(m => m.Name == name);
                if (fn is null)
                {
                    var receiverType = ReceiverTypeFromOccurrences(snapshot, actual, int.MaxValue, receiver.Split('.').Last());
                    if (receiverType is ClassType ct) fn = AllInstanceMethods(ct.Symbol).FirstOrDefault(m => m.Name == name);
                    else if (receiverType is StructType stt) fn = AllInstanceMethods(stt.Symbol).FirstOrDefault(m => m.Name == name);
                }
            }
            fn ??= model.Functions.FirstOrDefault(f => f.Name == name);
            cls = model.Classes.FirstOrDefault(c => c.Name == name);
            st = model.Structs.FirstOrDefault(s => s.Name == name);
            en = model.Enums.FirstOrDefault(e => e.Name == name);
        }
        if (fn is not null)
        {
            parameters.AddRange(fn.Parameters.Select(p => $"{p.Name}: {p.Type.DisplayName}"));
            label = $"fn {fn.Name}({string.Join(", ", parameters)}) -> {fn.ReturnType.DisplayName}";
        }
        else if (cls is not null)
        {
            parameters.AddRange(cls.ConstructorParameters.Select(p => $"{p.Name}: {p.Type.DisplayName}"));
            label = $"{cls.Name}({string.Join(", ", parameters)})";
        }
        else if (st is not null)
        {
            parameters.AddRange(st.Fields.Where(f => !f.IsStatic).Select(f => $"{f.Name}: {f.Type.DisplayName}"));
            label = $"{st.Name}({string.Join(", ", parameters)})";
        }
        else if (en is not null)
        {
            parameters.AddRange(en.Members.Select(m => m.Name));
            label = $"{en.Name}.{name}(...)";
        }
        else if (name == "print")
        {
            parameters.Add("...values");
            label = "print(...values)";
        }
        else if (snapshot.UsesStd && StdFunctions.Contains(name))
        {
            parameters.Add("...");
            label = $"std.{name}(...)";
        }
        else
        {
            return BuildExternalSignatureHelp(snapshot, actual, offset, name, activeParameter, calleeText);
        }
        if (activeParameter < 0) activeParameter = 0;
        if (parameters.Count > 0 && activeParameter >= parameters.Count) activeParameter = parameters.Count - 1;
        return new
        {
            signatures = new[]
            {
                new
                {
                    label,
                    parameters = parameters.Select(p => new { label = p }).ToArray(),
                },
            },
            activeSignature = 0,
            activeParameter,
        };
    }

    private object? BuildExternalSignatureHelp(AnalysisSnapshot snapshot, string actual, int offset, string name, int activeParameter, string calleeText)
    {
        var resolver = snapshot.Model?.Metadata;
        if (resolver is null) return null;
        var methods = new List<ExternalMethodInfo>();
        var dot = calleeText.LastIndexOf('.');
        if (dot > 0)
        {
            var receiver = calleeText[..dot].Trim();
            var expanded = ExpandReceiverAlias(snapshot, receiver, out var alias);
            if (alias is { IsStd: true }) return null;
            var typeInfo = FindExternalType(snapshot, expanded);
            if (typeInfo is not null)
            {
                methods.AddRange(resolver.FindMethods(typeInfo, name, staticOnly: true));
            }
            else
            {
                var receiverType = ResolveReceiverTypeAt(snapshot, actual, offset, expanded, receiver.Split('.').Last());
                if (receiverType is ExternalType external && resolver.FindTypeByCSharpName(external) is { } instanceInfo)
                {
                    methods.AddRange(resolver.FindMethods(instanceInfo, name, staticOnly: false).Where(m => !m.IsStatic));
                }
            }
        }
        else
        {
            foreach (var ns in ExternalSearchNamespaces(snapshot).Distinct(StringComparer.Ordinal))
            {
                foreach (var type in resolver.FindTypesInNamespace(ns))
                    methods.AddRange(resolver.FindMethods(type, name, staticOnly: true));
            }
        }
        methods = methods
            .GroupBy(m => ExternalMethodSignature(m, m.IsStatic), StringComparer.Ordinal)
            .Select(g => g.First())
            .OrderBy(m => Math.Abs(m.Parameters.Count - (activeParameter + 1)))
            .ToList();
        if (methods.Count == 0) return null;
        if (activeParameter < 0) activeParameter = 0;
        var signatures = methods.Select(method =>
        {
            var parameters = method.Parameters.Select(p => $"{p.Name}: {p.VeyraType.DisplayName}" +
                (p.HasDefault ? " = ..." : "")).ToList();
            return new
            {
                label = ExternalMethodSignature(method, method.IsStatic),
                parameters = parameters.Select(p => new { label = p }).ToArray(),
            };
        }).ToArray();
        var activeSignature = 0;
        var activeParameters = methods[0].Parameters.Count;
        if (activeParameters > 0 && activeParameter >= activeParameters) activeParameter = activeParameters - 1;
        return new
        {
            signatures,
            activeSignature,
            activeParameter,
        };
    }

    private static int FindOpenParenForCall(string text, CallExpression call)
    {
        var start = call.Callee.Span.End;
        var end = Math.Min(text.Length, call.Span.End);
        if (start < 0) start = 0;
        for (var i = Math.Clamp(start, 0, text.Length); i < end; i++)
        {
            if (text[i] == '(') return i;
        }
        return -1;
    }

    private static int FindLastOpenParen(string prefix)
    {
        var depth = 0;
        for (var i = prefix.Length - 1; i >= 0; i--)
        {
            var c = prefix[i];
            if (c == ')') depth++;
            else if (c == '(')
            {
                if (depth == 0) return i;
                depth--;
            }
            else if (c == '\n' && depth == 0) return -1;
        }
        return -1;
    }

    private static int CountTopLevelCommas(string text)
    {
        var depth = 0;
        var commas = 0;
        foreach (var c in text)
        {
            switch (c)
            {
                case '(' or '[' or '{': depth++; break;
                case ')' or ']' or '}': depth--; break;
                case ',' when depth == 0: commas++; break;
            }
        }
        return Math.Max(0, commas);
    }

    // -----------------------------------------------------------------------
    // Document symbols
    // -----------------------------------------------------------------------

    public object DocumentSymbols(string path)
    {
        var snapshot = _workspace.GetSnapshot(path);
        var actual = ActualPath(snapshot, path);
        if (actual is null || !snapshot.Parsed.TryGetValue(actual, out var parsed)) return Array.Empty<object>();
        var map = new LineMap(parsed.Source.Text);
        var symbols = new List<object>();
        foreach (var decl in parsed.Result.Unit.Declarations)
        {
            if (BuildDeclarationSymbol(decl, map, isMember: false) is { } symbol) symbols.Add(symbol);
        }
        // Top-level statements: expose variable declarations as outline entries.
        foreach (var stmt in parsed.Result.Unit.TopLevelStatements)
        {
            if (stmt is VariableDeclarationStatement v && AnalysisSnapshot.PathsEqual(v.Span.FilePath, actual))
            {
                symbols.Add(new
                {
                    name = v.Name,
                    detail = v.IsConst ? "const" : "variable",
                    kind = v.IsConst ? 14 : 13,
                    range = map.RangeOf(v.Span.Start, v.Span.Length),
                    selectionRange = map.RangeOf(v.NameSpan.Start, v.NameSpan.Length),
                });
            }
        }
        return symbols;
    }

    private object? BuildDeclarationSymbol(Declaration decl, LineMap map, bool isMember)
    {
        var range = map.RangeOf(decl.Span.Start, decl.Span.Length);
        var selection = map.RangeOf(decl.NameSpan.Start, decl.NameSpan.Length);
        switch (decl)
        {
            case NamespaceDeclaration ns:
            {
                var children = ns.Declarations.Select(d => BuildDeclarationSymbol(d, map, true)).Where(s => s is not null).ToList();
                return new { name = ns.Name, kind = 3, range, selectionRange = selection, children };
            }
            case ClassDeclaration cls:
            {
                var children = new List<object>();
                foreach (var p in cls.PrimaryParameters)
                    children.Add(new { name = p.Name, kind = 7, detail = "constructor parameter", range = map.RangeOf(p.Span.Start, p.Span.Length), selectionRange = map.RangeOf(p.NameSpan.Start, p.NameSpan.Length) });
                foreach (var f in cls.Fields)
                    if (BuildMemberSymbol(f, map) is { } fs) children.Add(fs);
                foreach (var m in cls.Methods)
                    if (BuildMemberSymbol(m, map) is { } ms) children.Add(ms);
                return new { name = cls.Name, kind = 5, range, selectionRange = selection, children };
            }
            case StructDeclaration st:
            {
                var children = new List<object>();
                foreach (var f in st.Fields)
                    if (BuildMemberSymbol(f, map) is { } fs) children.Add(fs);
                foreach (var m in st.Methods)
                    if (BuildMemberSymbol(m, map) is { } ms) children.Add(ms);
                return new { name = st.Name, kind = 23, range, selectionRange = selection, children };
            }
            case EnumDeclaration en:
            {
                var children = new List<object>();
                foreach (var m in en.Members)
                    children.Add(new { name = m.Name, kind = 22, range = map.RangeOf(m.Span.Start, m.Span.Length), selectionRange = map.RangeOf(m.NameSpan.Start, m.NameSpan.Length) });
                return new { name = en.Name, kind = 10, range, selectionRange = selection, children };
            }
            case FunctionDeclaration fn:
                return new
                {
                    name = fn.Name,
                    detail = fn.Parameters.Count == 0 ? "fn()" : $"fn({string.Join(", ", fn.Parameters.Select(p => p.Name))})",
                    kind = isMember ? 6 : 12,
                    range,
                    selectionRange = selection,
                };
            default:
                return null;
        }
    }

    private object? BuildMemberSymbol(SyntaxNode member, LineMap map)
    {
        switch (member)
        {
            case FieldDeclaration f:
                return new
                {
                    name = f.Name,
                    detail = f.IsStatic ? "static field" : "field",
                    kind = 8,
                    range = map.RangeOf(f.Span.Start, f.Span.Length),
                    selectionRange = map.RangeOf(f.NameSpan.Start, f.NameSpan.Length),
                };
            case FunctionDeclaration m:
                return new
                {
                    name = m.Name,
                    detail = m.IsStatic ? "static method" : "method",
                    kind = 6,
                    range = map.RangeOf(m.Span.Start, m.Span.Length),
                    selectionRange = map.RangeOf(m.NameSpan.Start, m.NameSpan.Length),
                };
            default:
                return null;
        }
    }

    // -----------------------------------------------------------------------
    // Formatting
    // -----------------------------------------------------------------------

    public object Format(string path)
    {
        var snapshot = _workspace.GetSnapshot(path);
        var actual = ActualPath(snapshot, path);
        if (actual is null) return Array.Empty<LspTextEdit>();
        var text = TextOf(snapshot, actual);
        string formatted;
        try
        {
            formatted = new VeyraFormatter(snapshot.Profile).Format(text);
        }
        catch
        {
            return Array.Empty<LspTextEdit>();
        }
        if (formatted == text) return Array.Empty<LspTextEdit>();
        var map = new LineMap(text);
        var fullRange = new LspRange(map.PositionOf(0), map.PositionOf(text.Length));
        return new[] { new LspTextEdit(fullRange, formatted) };
    }

    // -----------------------------------------------------------------------
    // Semantic tokens
    // -----------------------------------------------------------------------

    private static readonly string[] TokenTypes =
    {
        "namespace", "type", "class", "enum", "interface", "struct", "typeParameter", "parameter", "variable",
        "property", "enumMember", "event", "function", "method", "macro", "keyword", "modifier", "comment",
        "string", "number", "regexp", "operator", "decorator",
    };

    private static readonly string[] TokenModifiers =
    {
        "declaration", "definition", "readonly", "static", "deprecated", "abstract", "async", "modification",
        "documentation", "defaultLibrary",
    };

    public static object SemanticTokensLegend => new { tokenTypes = TokenTypes, tokenModifiers = TokenModifiers };

    private sealed record RawToken(int Start, int Length, int Type, int Modifiers);

    public object SemanticTokens(string path)
    {
        var snapshot = _workspace.GetSnapshot(path);
        var actual = ActualPath(snapshot, path);
        if (actual is null) return new { data = Array.Empty<int>() };
        var text = TextOf(snapshot, actual);
        var map = new LineMap(text);
        var raw = ComputeRawTokens(snapshot, actual, text, Occurrences(snapshot));
        return new { data = EncodeTokens(raw, text, map) };
    }

    public object SemanticTokensRange(string path, LspPosition start, LspPosition end)
    {
        var snapshot = _workspace.GetSnapshot(path);
        var actual = ActualPath(snapshot, path);
        if (actual is null) return new { data = Array.Empty<int>() };
        var text = TextOf(snapshot, actual);
        var map = new LineMap(text);
        var startOffset = map.OffsetOf(start);
        var endOffset = map.OffsetOf(end);
        if (endOffset < startOffset) (startOffset, endOffset) = (endOffset, startOffset);
        var raw = ComputeRawTokens(snapshot, actual, text, Occurrences(snapshot));
        var filtered = raw.Where(t => t.Start >= startOffset && t.Start + t.Length <= endOffset).ToList();
        return new { data = EncodeTokens(filtered, text, map) };
    }

    private static List<RawToken> ComputeRawTokens(AnalysisSnapshot snapshot, string actual, string text, List<Occurrence> occurrences)
    {
        var raw = new List<RawToken>();
        LexResult lex;
        try
        {
            lex = Lexer.Lex(new SourceText(text, actual), new LexerOptions { LayoutIndentation = false });
        }
        catch
        {
            return raw;
        }

        foreach (var comment in lex.Comments)
            raw.Add(new RawToken(comment.Span.Start, comment.Span.Length, 17, 0));

        foreach (var token in lex.Tokens)
        {
            if (token.Kind is TokenKind.EndOfFile or TokenKind.Newline or TokenKind.Indent or TokenKind.Dedent
                or TokenKind.Unknown or TokenKind.DocComment or TokenKind.Comma or TokenKind.Dot or TokenKind.Colon
                or TokenKind.Semicolon or TokenKind.LParen or TokenKind.RParen or TokenKind.LBrace or TokenKind.RBrace
                or TokenKind.LBracket or TokenKind.RBracket or TokenKind.At)
                continue;
            // Skip tokens that fall inside a comment span.
            if (lex.Comments.Any(c => token.Start >= c.Span.Start && token.End <= c.Span.End)) continue;
            switch (token.Kind)
            {
                case TokenKind.Number:
                    raw.Add(new RawToken(token.Start, token.Span.Length, 19, 0));
                    continue;
                case TokenKind.String or TokenKind.InterpolatedString or TokenKind.Char:
                    raw.Add(new RawToken(token.Start, token.Span.Length, 18, 0));
                    continue;
                case TokenKind.Identifier:
                    break;
                default:
                    if (IsOperatorToken(token.Kind))
                        raw.Add(new RawToken(token.Start, token.Span.Length, 21, 0));
                    continue;
            }
            var kind = token.Text;
            if (kind is "public" or "private" or "internal" or "static" or "const" or "override")
            {
                raw.Add(new RawToken(token.Start, token.Span.Length, 16, 0));
                continue;
            }
            if (token.IsKeyword || Keywords.Contains(kind) || token.Text is "true" or "false" or "null")
            {
                raw.Add(new RawToken(token.Start, token.Span.Length, 15, 0));
                continue;
            }
            var occurrence = occurrences.FirstOrDefault(o => AnalysisSnapshot.PathsEqual(o.Span.FilePath, actual) && o.Span.Start == token.Start && o.Span.Length == token.Span.Length);
            if (occurrence?.Symbol is { } symbol)
            {
                var (typeIndex, modifiers) = ClassifySymbol(symbol);
                raw.Add(new RawToken(token.Start, token.Span.Length, typeIndex, modifiers));
                continue;
            }
            if (occurrence?.NamespaceName is not null)
            {
                raw.Add(new RawToken(token.Start, token.Span.Length, 0, 0));
                continue;
            }
            // Heuristic fallback for identifiers the semantic model did not resolve (for example in incomplete code).
            var after = token.Span.End;
            while (after < text.Length && (text[after] == ' ' || text[after] == '\t')) after++;
            if (after < text.Length && text[after] == '(')
                raw.Add(new RawToken(token.Start, token.Span.Length, 12, 0));
        }
        return raw;
    }

    private static (int Type, int Modifiers) ClassifySymbol(Symbol symbol)
    {
        switch (symbol)
        {
            case ParameterSymbol:
                return (7, 0);
            case VariableSymbol v:
            {
                if (v.IsParameter || v.ParameterDeclaration is not null) return (7, 0);
                return (8, v.IsConst ? 4 : 0);
            }
            case FieldSymbol f:
                return (9, (f.IsConst ? 4 : 0) | (f.IsStatic ? 8 : 0));
            case EnumMemberSymbol:
                return (10, 0);
            case ClassSymbol:
                return (2, 0);
            case StructSymbol:
                return (5, 0);
            case EnumSymbol:
                return (3, 0);
            case FunctionSymbol fn:
                if (fn.IsMethod) return (13, fn.IsStatic ? 8 : 0);
                if (fn.IsNative) return (12, 512);
                return (12, 0);
            case TypeSymbol:
                return (1, 0);
            default:
                return (8, 0);
        }
    }

    private static bool IsOperatorToken(TokenKind kind) => kind switch
    {
        TokenKind.Plus or TokenKind.Minus or TokenKind.Star or TokenKind.Slash or TokenKind.Percent
            or TokenKind.PlusPlus or TokenKind.MinusMinus or TokenKind.PlusEquals or TokenKind.MinusEquals
            or TokenKind.StarEquals or TokenKind.SlashEquals or TokenKind.PercentEquals or TokenKind.AmpEquals
            or TokenKind.PipeEquals or TokenKind.CaretEquals or TokenKind.LessLessEquals or TokenKind.GreaterGreaterEquals
            or TokenKind.Equals or TokenKind.EqualEqual or TokenKind.BangEquals or TokenKind.Less or TokenKind.LessEqual
            or TokenKind.Greater or TokenKind.GreaterEqual or TokenKind.Bang or TokenKind.AmpAmp or TokenKind.PipePipe
            or TokenKind.Amp or TokenKind.Pipe or TokenKind.Caret or TokenKind.Tilde or TokenKind.LessLess
            or TokenKind.GreaterGreater or TokenKind.Arrow or TokenKind.FatArrow or TokenKind.Question
            or TokenKind.QuestionQuestion or TokenKind.DotDot => true,
        _ => false,
    };

    private static List<int> EncodeTokens(List<RawToken> raw, string text, LineMap map)
    {
        var data = new List<int>();
        var lastLine = 0;
        var lastChar = 0;
        var hasLast = false;
        var items = new List<(int Line, int Char, int Length, int Type, int Mods)>();
        foreach (var token in raw.OrderBy(t => t.Start))
        {
            var start = Math.Clamp(token.Start, 0, text.Length);
            var end = Math.Clamp(token.Start + token.Length, start, text.Length);
            if (end <= start) continue;
            var pos = start;
            while (pos < end)
            {
                var p = map.PositionOf(pos);
                var lineEnd = map.LineEnd(p.Line);
                var segmentEnd = Math.Min(end, lineEnd);
                if (segmentEnd <= pos) segmentEnd = Math.Min(end, pos + 1);
                var length = segmentEnd - pos;
                if (length > 0) items.Add((p.Line, p.Character, length, token.Type, token.Modifiers));
                pos = segmentEnd;
            }
        }
        // Remove overlaps (comments and tokens should not overlap, but incomplete code can produce duplicates).
        var filtered = new List<(int Line, int Char, int Length, int Type, int Mods)>();
        var occupied = new List<(int Line, int Start, int End)>();
        foreach (var item in items)
        {
            var overlaps = filtered.Any(f => f.Line == item.Line && item.Char < f.Char + f.Length && item.Char + item.Length > f.Char);
            if (!overlaps) filtered.Add(item);
        }
        foreach (var item in filtered)
        {
            if (!hasLast)
            {
                data.Add(item.Line);
                data.Add(item.Char);
                lastLine = item.Line;
                lastChar = item.Char;
                hasLast = true;
            }
            else
            {
                var deltaLine = item.Line - lastLine;
                var deltaChar = deltaLine == 0 ? item.Char - lastChar : item.Char;
                if (deltaLine < 0 || (deltaLine == 0 && deltaChar < 0)) continue;
                data.Add(deltaLine);
                data.Add(deltaChar);
                lastLine = item.Line;
                lastChar = item.Char;
            }
            data.Add(item.Length);
            data.Add(item.Type);
            data.Add(item.Mods);
        }
        return data;
    }
}
