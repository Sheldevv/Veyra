using Veyra.Core.Types;

namespace Veyra.Interop;

public abstract record CType;
public sealed record CPrimitiveType(string Name) : CType;
public sealed record CPointerType(CType Element) : CType;
public sealed record CStructType(string Name) : CType;
public sealed record CEnumType(string Name) : CType;
public sealed record CArrayType(CType Element, int? Length) : CType;

public sealed record NativeParameter(string Name, CType Type);
public sealed record NativeField(string Name, CType Type);

public sealed class NativeFunction
{
    public string Name { get; set; } = "";
    public CType ReturnType { get; set; } = new CPrimitiveType("void");
    public List<NativeParameter> Parameters { get; } = new();
    public bool IsVariadic { get; set; }
}

public sealed class NativeStruct
{
    public string Name { get; set; } = "";
    public List<NativeField> Fields { get; } = new();
}

public sealed record NativeEnumMember(string Name, long Value);

public sealed class NativeEnum
{
    public string Name { get; set; } = "";
    public List<NativeEnumMember> Members { get; } = new();
}

public sealed class NativeHeader
{
    public string FilePath { get; set; } = "";
    public string LibraryName { get; set; } = "";
    public List<NativeFunction> Functions { get; } = new();
    public List<NativeStruct> Structs { get; } = new();
    public List<NativeEnum> Enums { get; } = new();
    public List<string> Diagnostics { get; } = new();
}

/// <summary>Maps parsed C declarations to Veyra and C# types.</summary>
public static class NativeTypeMapper
{
    public static VeyraType ToVeyraType(CType type, bool isParameter)
    {
        switch (type)
        {
            case CPrimitiveType p:
                return p.Name switch
                {
                    "void" => PrimitiveType.Void,
                    "int" => PrimitiveType.Int,
                    "unsigned int" or "unsigned" => PrimitiveType.UInt,
                    "short" => PrimitiveType.Short,
                    "unsigned short" => PrimitiveType.UShort,
                    "long" or "long long" => PrimitiveType.Long,
                    "unsigned long" or "unsigned long long" => PrimitiveType.ULong,
                    "signed char" => PrimitiveType.SByte,
                    "unsigned char" => PrimitiveType.Byte,
                    "char" => PrimitiveType.SByte,
                    "float" => PrimitiveType.Float,
                    "double" => PrimitiveType.Double,
                    "bool" => PrimitiveType.Bool,
                    "size_t" => PrimitiveType.ULong,
                    "ssize_t" => PrimitiveType.Long,
                    "intptr_t" => PrimitiveType.Long,
                    "uintptr_t" => PrimitiveType.ULong,
                    _ => PrimitiveType.Int,
                };
            case CPointerType pointer:
                if (isParameter && pointer.Element is CPrimitiveType { Name: "char" or "signed char" })
                    return PrimitiveType.String;
                return new ExternalType("global::System.IntPtr", "IntPtr", isValueType: true);
            case CFunctionPointer:
                return new ExternalType("global::System.IntPtr", "IntPtr", isValueType: true);
            case CArrayType array:
                return ToVeyraType(array.Element, isParameter);
            case CStructType s:
                return new ExternalType(s.Name, s.Name, isValueType: true);
            case CEnumType e:
                return new ExternalType(e.Name, e.Name, isValueType: true);
            default:
                return new ExternalType("global::System.IntPtr", "IntPtr", isValueType: true);
        }
    }

    public static string ToCSharpType(CType type, bool isParameter)
    {
        switch (type)
        {
            case CPrimitiveType p:
                return p.Name switch
                {
                    "void" => "void",
                    "int" => "int",
                    "unsigned int" or "unsigned" => "uint",
                    "short" => "short",
                    "unsigned short" => "ushort",
                    "long" or "long long" => "long",
                    "unsigned long" or "unsigned long long" => "ulong",
                    "signed char" => "sbyte",
                    "unsigned char" => "byte",
                    "char" => "sbyte",
                    "float" => "float",
                    "double" => "double",
                    "bool" => "bool",
                    "size_t" => "ulong",
                    "ssize_t" => "long",
                    _ => "int",
                };
            case CPointerType pointer:
                if (isParameter && pointer.Element is CPrimitiveType { Name: "char" or "signed char" }) return "string";
                return "global::System.IntPtr";
            case CFunctionPointer:
            case CArrayType:
                return "global::System.IntPtr";
            case CStructType s:
                return s.Name;
            case CEnumType e:
                return e.Name;
            default:
                return "global::System.IntPtr";
        }
    }
}

// Marker type used internally for function pointers.
public sealed record CFunctionPointer : CType;

/// <summary>Parses a subset of C headers: function prototypes, structs, enums and typedefs.</summary>
public static class NativeHeaderParser
{
    private static readonly Dictionary<string, CPrimitiveType> BuiltinTypedefs = new(StringComparer.Ordinal)
    {
        ["int8_t"] = new("signed char"),
        ["uint8_t"] = new("unsigned char"),
        ["int16_t"] = new("short"),
        ["uint16_t"] = new("unsigned short"),
        ["int32_t"] = new("int"),
        ["uint32_t"] = new("unsigned int"),
        ["int64_t"] = new("long long"),
        ["uint64_t"] = new("unsigned long long"),
        ["size_t"] = new("size_t"),
        ["ssize_t"] = new("ssize_t"),
        ["intptr_t"] = new("intptr_t"),
        ["uintptr_t"] = new("uintptr_t"),
        ["bool"] = new("bool"),
    };

    public static NativeHeader Parse(string text, string filePath, string libraryName)
    {
        var header = new NativeHeader { FilePath = filePath, LibraryName = libraryName };
        var typedefs = new Dictionary<string, CType>(StringComparer.Ordinal);
        foreach (var pair in BuiltinTypedefs) typedefs[pair.Key] = pair.Value;
        var cleaned = StripCommentsAndPreprocessor(text);
        var tokens = Tokenize(cleaned);
        var index = 0;

        while (index < tokens.Count)
        {
            var start = index;
            var braceIndex = -1;
            var depth = 0;
            var end = -1;
            for (var i = index; i < tokens.Count; i++)
            {
                var t = tokens[i].Text;
                if (t == "{" )
                {
                    if (depth == 0 && braceIndex < 0) braceIndex = i;
                    depth++;
                }
                else if (t == "}")
                {
                    depth--;
                }
                else if (t == ";" && depth == 0)
                {
                    end = i;
                    break;
                }
            }
            if (end < 0) end = tokens.Count - 1;

            if (braceIndex >= 0 && braceIndex < end)
            {
                ParseBlockDeclaration(header, tokens, start, braceIndex, end, typedefs);
            }
            else
            {
                ParseSimpleDeclaration(header, tokens, start, end, typedefs);
            }
            index = end + 1;
        }

        return header;
    }

    private static string StripCommentsAndPreprocessor(string text)
    {
        var result = new char[text.Length];
        var inLineComment = false;
        var inBlockComment = false;
        var inString = false;
        var inPreprocessor = false;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            var next = i + 1 < text.Length ? text[i + 1] : '\0';
            if (inLineComment)
            {
                if (c == '\n') { inLineComment = false; result[i] = '\n'; } else result[i] = ' ';
                continue;
            }
            if (inBlockComment)
            {
                if (c == '*' && next == '/') { inBlockComment = false; result[i] = ' '; result[i + 1] = ' '; i++; continue; }
                result[i] = c == '\n' ? '\n' : ' ';
                continue;
            }
            if (inPreprocessor)
            {
                if (c == '\\' && next == '\n') { result[i] = ' '; result[i + 1] = '\n'; i++; continue; }
                if (c == '\n') { inPreprocessor = false; result[i] = '\n'; } else result[i] = ' ';
                continue;
            }
            if (inString)
            {
                result[i] = c;
                if (c == '\\' && i + 1 < text.Length) { result[i + 1] = next; i++; continue; }
                if (c == '"') inString = false;
                continue;
            }
            if (c == '/' && next == '/') { inLineComment = true; result[i] = ' '; result[i + 1] = ' '; i++; continue; }
            if (c == '/' && next == '*') { inBlockComment = true; result[i] = ' '; result[i + 1] = ' '; i++; continue; }
            if (c == '#' && IsAtLineStart(text, i)) { inPreprocessor = true; result[i] = ' '; continue; }
            if (c == '"') inString = true;
            result[i] = c;
        }
        return new string(result);
    }

    private static bool IsAtLineStart(string text, int index)
    {
        for (var i = index - 1; i >= 0; i--)
        {
            if (text[i] == '\n') return true;
            if (!char.IsWhiteSpace(text[i])) return false;
        }
        return true;
    }

    private sealed record Tok(string Text, bool IsIdentifier, bool IsNumber);

    private static List<Tok> Tokenize(string text)
    {
        var tokens = new List<Tok>();
        var i = 0;
        while (i < text.Length)
        {
            var c = text[i];
            if (char.IsWhiteSpace(c)) { i++; continue; }
            if (char.IsLetter(c) || c == '_')
            {
                var start = i;
                while (i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] == '_')) i++;
                tokens.Add(new Tok(text[start..i], true, false));
                continue;
            }
            if (char.IsDigit(c))
            {
                var start = i;
                while (i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] == '.')) i++;
                tokens.Add(new Tok(text[start..i], false, true));
                continue;
            }
            if (c == '.' && i + 2 < text.Length && text[i + 1] == '.' && text[i + 2] == '.')
            {
                tokens.Add(new Tok("...", false, false));
                i += 3;
                continue;
            }
            tokens.Add(new Tok(c.ToString(), false, false));
            i++;
        }
        return tokens;
    }

    private static void ParseBlockDeclaration(NativeHeader header, List<Tok> tokens, int start, int braceIndex, int end, Dictionary<string, CType> typedefs)
    {
        var prefix = tokens.GetRange(start, braceIndex - start).Select(t => t.Text).ToList();
        var body = tokens.GetRange(braceIndex + 1, end - braceIndex - 1);
        // Find alias/tag tokens after the matching closing brace.
        var closeIndex = -1;
        var depth = 0;
        for (var i = braceIndex; i < end; i++)
        {
            if (tokens[i].Text == "{") depth++;
            else if (tokens[i].Text == "}") { depth--; if (depth == 0) { closeIndex = i; break; } }
        }
        if (closeIndex < 0) return;
        var after = tokens.GetRange(closeIndex + 1, end - closeIndex - 1).Select(t => t.Text).ToList();

        if (prefix.Contains("enum"))
        {
            var enumName = after.FirstOrDefault() ?? prefix.SkipWhile(t => t != "enum").Skip(1).FirstOrDefault() ?? "AnonymousEnum";
            var nativeEnum = new NativeEnum { Name = enumName };
            long next = 0;
            foreach (var memberTokens in SplitTopLevel(body, ","))
            {
                if (memberTokens.Count == 0) continue;
                var memberName = memberTokens[0].Text;
                long value = next;
                var eq = memberTokens.FindIndex(t => t.Text == "=");
                if (eq >= 0 && eq + 1 < memberTokens.Count)
                {
                    value = ParseConstant(memberTokens.GetRange(eq + 1, memberTokens.Count - eq - 1), nativeEnum);
                }
                nativeEnum.Members.Add(new NativeEnumMember(memberName, value));
                next = value + 1;
            }
            header.Enums.Add(nativeEnum);
            typedefs[enumName] = new CEnumType(enumName);
            return;
        }

        // struct or union
        List<NativeField> fields;
        var open = braceIndex + 1;
        var close = closeIndex;
        fields = ParseFields(tokens.GetRange(open, close - open), typedefs);
        var tag = prefix.SkipWhile(t => t != "struct" && t != "union").Skip(1).FirstOrDefault();
        var alias = after.FirstOrDefault(a => a != "__attribute__");
        var structName = alias ?? tag ?? "AnonymousStruct";
        var nativeStruct = new NativeStruct { Name = structName };
        nativeStruct.Fields.AddRange(fields);
        header.Structs.Add(nativeStruct);
        typedefs[structName] = new CStructType(structName);
        if (tag is not null) typedefs[tag] = new CStructType(structName);
    }

    private static List<NativeField> ParseFields(List<Tok> tokens, Dictionary<string, CType> typedefs)
    {
        var fields = new List<NativeField>();
        foreach (var fieldTokens in SplitTopLevel(tokens, ";"))
        {
            if (fieldTokens.Count == 0) continue;
            var texts = fieldTokens.Select(t => t.Text).ToList();
            if (texts.Contains("(") && texts.Contains("*"))
            {
                // Function pointer field: represent as IntPtr unless it is a real nested struct.
                var nameIndex = texts.FindIndex(t => t == "*");
                var fieldName = nameIndex + 1 < texts.Count ? texts[nameIndex + 1] : "callback";
                fields.Add(new NativeField(fieldName, new CPointerType(new CPrimitiveType("void"))));
                continue;
            }
            // Bitfields: drop ": N".
            var colon = texts.IndexOf(":");
            if (colon >= 0)
            {
                texts = texts.GetRange(0, colon);
            }
            if (texts.Count < 2) continue;
            // The field name is the last identifier before any '[' suffix.
            var nameIdx = texts.Count - 1;
            while (nameIdx >= 0 && (texts[nameIdx] == "]" || texts[nameIdx] == "[" || IsNumberText(texts[nameIdx]))) nameIdx--;
            if (nameIdx < 1) continue;
            var fieldNameText = texts[nameIdx];
            var typeTokens = texts.GetRange(0, nameIdx);
            var type = ParseCType(typeTokens, typedefs, out _);
            var arrayStart = texts.IndexOf("[", nameIdx);
            if (arrayStart >= 0)
            {
                var length = arrayStart + 1 < texts.Count && int.TryParse(texts[arrayStart + 1], out var n) ? n : (int?)null;
                type = new CArrayType(type, length);
            }
            fields.Add(new NativeField(fieldNameText, type));
        }
        return fields;
    }

    private static void ParseSimpleDeclaration(NativeHeader header, List<Tok> tokens, int start, int end, Dictionary<string, CType> typedefs)
    {
        if (end <= start) return;
        var range = tokens.GetRange(start, end - start);
        var texts = range.Select(t => t.Text).ToList();

        // typedef
        if (texts[0] == "typedef")
        {
            // typedef struct Tag Alias; or typedef <type> Alias;
            if (texts.Count >= 4 && (texts[1] == "struct" || texts[1] == "union" || texts[1] == "enum"))
            {
                var kind = texts[1];
                var tag = texts[2];
                var alias = texts[^1];
                if (kind == "enum") typedefs[alias] = new CEnumType(alias);
                else typedefs[alias] = new CStructType(tag == alias ? alias : alias);
                if (!header.Structs.Any(s => s.Name == alias) && kind != "enum")
                    header.Structs.Add(new NativeStruct { Name = alias });
                return;
            }
            // typedef <type> (*Name)(params); function pointer typedef -> pointer
            var star = texts.IndexOf("*");
            if (star >= 0 && star + 1 < texts.Count)
            {
                var alias = texts[star + 1].Trim('(', ')');
                if (alias.Length > 0) typedefs[alias] = new CPointerType(new CPrimitiveType("void"));
                return;
            }
            var aliasName = texts[^1];
            var type = ParseCType(texts.GetRange(1, texts.Count - 2), typedefs, out _);
            typedefs[aliasName] = type;
            return;
        }

        // Function prototype: find '(' at depth 0
        var open = -1;
        var depth = 0;
        for (var i = 0; i < texts.Count; i++)
        {
            if (texts[i] == "(" && depth == 0)
            {
                open = i;
                break;
            }
        }
        if (open <= 0) return;
        closeParen(texts, open, out var close);
        if (close < 0) return;

        // Function pointer variable: identifier before '(' after '*'
        var nameIndex = open - 1;
        if (nameIndex < 0) return;
        var functionName = texts[nameIndex];
        if (functionName == "*" || functionName == ")") return;
        if (!IsIdentifierText(functionName)) return;
        if (texts.Take(open - 1).Contains("*") && texts[open - 2] == "(") return;

        var retTokens = texts.GetRange(0, nameIndex);
        // Strip calling convention macros like __stdcall, __cdecl, WINAPI
        retTokens = retTokens.Where(t => !IsCallingConvention(t)).ToList();
        if (retTokens.Count == 0) return;
        var returnType = ParseCType(retTokens, typedefs, out _);

        var fn = new NativeFunction { Name = functionName, ReturnType = returnType };
        var paramTokens = range.GetRange(open + 1, close - open - 1);
        foreach (var param in SplitTopLevel(paramTokens, ","))
        {
            var ptexts = param.Select(t => t.Text).ToList();
            if (ptexts.Count == 0) continue;
            if (ptexts.Count == 1 && ptexts[0] == "void") continue;
            if (ptexts.Contains("...")) { fn.IsVariadic = true; continue; }
            var pname = ptexts.Count >= 2 && IsIdentifierText(ptexts[^1]) && !IsTypeKeywordOnly(ptexts[^1]) ? ptexts[^1] : $"arg{fn.Parameters.Count}";
            var ptypeTexts = pname.StartsWith("arg") && ptexts[^1] == pname && ptexts.Count == 1 ? ptexts : ptexts.GetRange(0, ptexts.Count - 1);
            // If the last token is a type keyword (unnamed parameter), keep all tokens as the type.
            if (IsTypeKeywordOnly(pname) || pname is "int" or "char" or "void" or "float" or "double" or "long" or "short" or "unsigned" or "signed" or "const" or "struct" or "enum")
            {
                ptypeTexts = ptexts;
                pname = $"arg{fn.Parameters.Count}";
            }
            var ptype = ParseCType(ptypeTexts, typedefs, out _);
            if (ptypeTexts.Contains("(*") || ptexts.Contains("*") && ptexts.Contains("("))
                ptype = new CPointerType(new CPrimitiveType("void"));
            fn.Parameters.Add(new NativeParameter(pname, ptype));
        }
        header.Functions.Add(fn);
    }

    private static bool IsCallingConvention(string t) => t is "__stdcall" or "__cdecl" or "__fastcall" or "WINAPI" or "APIENTRY" or "CALLBACK";

    private static bool IsTypeKeywordOnly(string t) => false;

    private static bool IsIdentifierText(string text) => text.Length > 0 && (char.IsLetter(text[0]) || text[0] == '_');

    private static bool IsNumberText(string text) => text.Length > 0 && char.IsDigit(text[0]);

    private static void closeParen(List<string> texts, int open, out int close)
    {
        var depth = 0;
        close = -1;
        for (var i = open; i < texts.Count; i++)
        {
            if (texts[i] == "(") depth++;
            else if (texts[i] == ")") { depth--; if (depth == 0) { close = i; return; } }
        }
    }

    private static List<List<Tok>> SplitTopLevel(List<Tok> tokens, string separator)
    {
        var parts = new List<List<Tok>>();
        var current = new List<Tok>();
        var paren = 0;
        var bracket = 0;
        var angle = 0;
        foreach (var token in tokens)
        {
            if (token.Text == "(") paren++;
            else if (token.Text == ")") paren--;
            else if (token.Text == "[") bracket++;
            else if (token.Text == "]") bracket--;
            else if (token.Text == "<") angle++;
            else if (token.Text == ">") angle--;
            if (token.Text == separator && paren == 0 && bracket == 0 && angle == 0)
            {
                parts.Add(current);
                current = new List<Tok>();
                continue;
            }
            current.Add(token);
        }
        parts.Add(current);
        return parts;
    }

    private static long ParseConstant(List<Tok> tokens, NativeEnum current)
    {
        if (tokens.Count == 0) return 0;
        var negative = tokens[0].Text == "-";
        if (negative) tokens = tokens.GetRange(1, tokens.Count - 1);
        if (tokens.Count == 0) return 0;
        var text = tokens[0].Text;
        long value;
        if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase) &&
            long.TryParse(text[2..], System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out var hex))
            value = hex;
        else if (!long.TryParse(text.TrimEnd('u', 'U', 'l', 'L'), out value))
        {
            var existing = current.Members.LastOrDefault(m => m.Name == text);
            value = existing?.Value ?? 0;
        }
        return negative ? -value : value;
    }

    private static CType ParseCType(List<string> rawTokens, Dictionary<string, CType> typedefs, out string? error)
    {
        error = null;
        var tokens = rawTokens.Where(t => t is not ("const" or "volatile" or "restrict" or "__restrict" or "register" or "static" or "extern" or "inline" or "__inline" or "__extension__")).ToList();

        // Pointer suffix: split at first bare '*'
        var starIndex = tokens.IndexOf("*");
        var pointerDepth = 0;
        if (starIndex >= 0)
        {
            for (var i = starIndex; i < tokens.Count; i++)
            {
                if (tokens[i] == "*") pointerDepth++;
                else if (tokens[i] is "const" or "restrict" or "volatile") continue;
                else break;
            }
            tokens = tokens.GetRange(0, starIndex);
        }

        CType baseType;
        if (tokens.Count == 0)
        {
            baseType = new CPrimitiveType("void");
        }
        else if (tokens[0] == "struct" || tokens[0] == "union")
        {
            baseType = new CStructType(tokens.Count > 1 ? tokens[1] : "AnonymousStruct");
        }
        else if (tokens[0] == "enum")
        {
            baseType = new CEnumType(tokens.Count > 1 ? tokens[1] : "AnonymousEnum");
        }
        else if (tokens[0] == "unsigned" || tokens[0] == "signed")
        {
            var signed = tokens[0] == "signed";
            var rest = string.Join(" ", tokens.Skip(1));
            baseType = new CPrimitiveType(rest switch
            {
                "" when signed => "int",
                "" => "unsigned int",
                "char" => signed ? "signed char" : "unsigned char",
                "short" or "short int" => signed ? "short" : "unsigned short",
                "int" => signed ? "int" : "unsigned int",
                "long" or "long int" => signed ? "long" : "unsigned long",
                "long long" or "long long int" => signed ? "long long" : "unsigned long long",
                _ => signed ? "int" : "unsigned int",
            });
        }
        else if (tokens[0] == "long")
        {
            baseType = new CPrimitiveType(tokens.Count > 1 && tokens[1] == "double" ? "double" : tokens.Count > 1 && tokens[1] == "long" ? "long long" : "long");
        }
        else if (tokens[0] == "short")
        {
            baseType = new CPrimitiveType("short");
        }
        else if (tokens[0] == "int")
        {
            baseType = new CPrimitiveType("int");
        }
        else if (tokens[0] == "char")
        {
            baseType = new CPrimitiveType("char");
        }
        else if (tokens[0] == "float")
        {
            baseType = new CPrimitiveType("float");
        }
        else if (tokens[0] == "double")
        {
            baseType = new CPrimitiveType("double");
        }
        else if (tokens[0] == "void")
        {
            baseType = new CPrimitiveType("void");
        }
        else if (tokens[0] == "_Bool" || tokens[0] == "bool")
        {
            baseType = new CPrimitiveType("bool");
        }
        else if (typedefs.TryGetValue(tokens[0], out var aliased))
        {
            baseType = aliased;
        }
        else
        {
            error = $"Unknown C type '{tokens[0]}'.";
            baseType = new CPointerType(new CPrimitiveType("void"));
        }

        for (var i = 0; i < pointerDepth; i++)
            baseType = new CPointerType(baseType);
        return baseType;
    }
}
