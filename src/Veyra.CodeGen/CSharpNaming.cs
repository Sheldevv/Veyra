namespace Veyra.CodeGen;

/// <summary>C# identifier and literal helpers shared by the generator.</summary>
public static class CSharpNaming
{
    private static readonly HashSet<string> Keywords = new(StringComparer.Ordinal)
    {
        "abstract", "as", "base", "bool", "break", "byte", "case", "catch", "char", "checked", "class", "const",
        "continue", "decimal", "default", "delegate", "do", "double", "else", "enum", "event", "explicit", "extern",
        "false", "finally", "fixed", "float", "for", "foreach", "goto", "if", "implicit", "in", "int", "interface",
        "internal", "is", "lock", "long", "namespace", "new", "null", "object", "operator", "out", "override",
        "params", "private", "protected", "public", "readonly", "ref", "return", "sbyte", "sealed", "short",
        "sizeof", "stackalloc", "static", "string", "struct", "switch", "this", "throw", "true", "try", "typeof",
        "uint", "ulong", "unchecked", "unsafe", "ushort", "using", "virtual", "void", "volatile", "while",
        "add", "alias", "and", "ascending", "async", "await", "by", "descending", "dynamic", "equals", "file",
        "from", "get", "global", "group", "init", "into", "join", "let", "managed", "nameof", "not", "on", "or",
        "orderby", "partial", "record", "remove", "required", "scoped", "select", "set", "unmanaged", "value",
        "var", "when", "where", "with", "yield",
    };

    public static string Sanitize(string name)
    {
        if (string.IsNullOrEmpty(name)) return "_";
        if (Keywords.Contains(name)) return "@" + name;
        return name;
    }
}
