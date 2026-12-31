using Veyra.Core;
using System.Text;
using Veyra.Core.Diagnostics;
using Veyra.Core.Symbols;
using Veyra.Core.Syntax;

namespace Veyra.Profiles;

public enum BlockStyle
{
    Brace,
    Layout,
    Keyword,
}

public static class KeywordRoles
{
    public static readonly IReadOnlyDictionary<string, string> Defaults = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["function"] = "fn",
        ["return"] = "return",
        ["if"] = "if",
        ["else"] = "else",
        ["elif"] = "elif",
        ["while"] = "while",
        ["for"] = "for",
        ["in"] = "in",
        ["loop"] = "loop",
        ["break"] = "break",
        ["continue"] = "continue",
        ["class"] = "class",
        ["extends"] = "extends",
        ["override"] = "override",
        ["struct"] = "struct",
        ["enum"] = "enum",
        ["self"] = "self",
        ["super"] = "super",
        ["import"] = "import",
        ["using"] = "using",
        ["as"] = "as",
        ["switch"] = "switch",
        ["case"] = "case",
        ["default"] = "default",
        ["match"] = "match",
        ["try"] = "try",
        ["catch"] = "catch",
        ["finally"] = "finally",
        ["throw"] = "throw",
        ["new"] = "new",
        ["true"] = "true",
        ["false"] = "false",
        ["null"] = "null",
        ["then"] = "then",
        ["do"] = "do",
        ["end"] = "end",
        ["public"] = "public",
        ["private"] = "private",
        ["internal"] = "internal",
        ["static"] = "static",
        ["namespace"] = "namespace",
    };

    public static readonly IReadOnlyList<string> OptionalOperators = new[] { "and", "or", "not" };

    public static readonly IReadOnlySet<string> All = new HashSet<string>(Defaults.Keys.Concat(OptionalOperators), StringComparer.Ordinal);
}

public enum TemplatePartKind
{
    Word,
    Symbol,
    Name,
    RequiredType,
    OptionalType,
    Value,
    Parameters,
}

public sealed record TemplatePart(TemplatePartKind Kind, string Text = "");

/// <summary>A declarative variable declaration template, e.g. <c>let {name} {:type?} = {value}</c>.</summary>
public sealed class VariableTemplate
{
    public string Raw { get; }
    public bool IsImmutable { get; }
    public IReadOnlyList<TemplatePart> Parts { get; }

    public VariableTemplate(string raw, bool isImmutable, IReadOnlyList<TemplatePart> parts)
    {
        Raw = raw;
        IsImmutable = isImmutable;
        Parts = parts;
    }

    public bool HasValuePart => Parts.Any(p => p.Kind == TemplatePartKind.Value);
    public bool HasRequiredTypePart => Parts.Any(p => p.Kind == TemplatePartKind.RequiredType);

    /// <summary>True when the template has no literal words or symbols (a bare <c>{name} = {value}</c> form).</summary>
    public bool IsImplicitForm => Parts.All(p => p.Kind is TemplatePartKind.Name or TemplatePartKind.OptionalType or TemplatePartKind.RequiredType or TemplatePartKind.Value);

    /// <summary>The leading literal word of the template (for example <c>let</c> or <c>const</c>), when present.</summary>
    public string? LeadingKeyword => Parts.Count > 0 && Parts[0].Kind == TemplatePartKind.Word ? Parts[0].Text : null;

    public IEnumerable<string> LiteralWords => Parts.Where(p => p.Kind == TemplatePartKind.Word).Select(p => p.Text);

    public static VariableTemplate? TryParse(string raw, bool isImmutable, List<Diagnostic>? diagnostics, SourceSpan span)
    {
        var parts = new List<TemplatePart>();
        var literal = new StringBuilder();
        var errors = new List<string>();

        void FlushLiteral()
        {
            if (literal.Length == 0) return;
            TokenizeLiteral(literal.ToString(), parts);
            literal.Clear();
        }

        for (var i = 0; i < raw.Length; i++)
        {
            var c = raw[i];
            if (c == '{')
            {
                FlushLiteral();
                var close = raw.IndexOf('}', i + 1);
                if (close < 0)
                {
                    errors.Add("Unterminated placeholder (missing '}').");
                    break;
                }
                var content = raw[(i + 1)..close].Trim();
                switch (content)
                {
                    case "name": parts.Add(new TemplatePart(TemplatePartKind.Name)); break;
                    case ":type": parts.Add(new TemplatePart(TemplatePartKind.RequiredType)); break;
                    case ":type?": parts.Add(new TemplatePart(TemplatePartKind.OptionalType)); break;
                    case "value": parts.Add(new TemplatePart(TemplatePartKind.Value)); break;
                    case "parameters": parts.Add(new TemplatePart(TemplatePartKind.Parameters)); break;
                    default:
                        errors.Add($"Unknown placeholder '{{{content}}}'. Valid placeholders: {{name}}, {{:type}}, {{:type?}}, {{value}}, {{parameters}}.");
                        break;
                }
                i = close;
            }
            else if (c == '}')
            {
                errors.Add("Unexpected '}' in template.");
            }
            else
            {
                literal.Append(c);
            }
        }
        FlushLiteral();

        if (parts.Count(p => p.Kind == TemplatePartKind.Name) != 1)
            errors.Add("Variable templates must contain exactly one {name} placeholder.");
        var valueCount = parts.Count(p => p.Kind == TemplatePartKind.Value);
        if (valueCount > 1)
            errors.Add("Variable templates may contain at most one {value} placeholder.");
        if (valueCount == 0 && !parts.Any(p => p.Kind == TemplatePartKind.RequiredType))
            errors.Add("Variable templates need {value} or {:type}.");
        if (parts.Any(p => p.Kind == TemplatePartKind.Parameters))
            errors.Add("{parameters} is only valid in function templates, not variable templates.");

        if (errors.Count > 0)
        {
            if (diagnostics is not null)
            {
                foreach (var error in errors)
                    diagnostics.Add(new Diagnostic("VEY4101", DiagnosticSeverity.Error, $"Invalid variable template '{raw}': {error}", span));
            }
            return null;
        }

        return new VariableTemplate(raw, isImmutable, parts);
    }

    private static readonly string[] TwoCharSymbols =
    {
        "->", "=>", "==", "!=", "<=", ">=", "+=", "-=", "*=", "/=", "%=", "&&", "||", "++", "--", "..", "??", "<<", ">>",
    };

    private static void TokenizeLiteral(string text, List<TemplatePart> parts)
    {
        var i = 0;
        while (i < text.Length)
        {
            var c = text[i];
            if (char.IsWhiteSpace(c)) { i++; continue; }
            if (char.IsLetter(c) || c == '_')
            {
                var start = i;
                while (i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] == '_')) i++;
                parts.Add(new TemplatePart(TemplatePartKind.Word, text[start..i]));
                continue;
            }
            if (char.IsDigit(c))
            {
                var start = i;
                while (i < text.Length && char.IsDigit(text[i])) i++;
                parts.Add(new TemplatePart(TemplatePartKind.Symbol, text[start..i]));
                continue;
            }
            var matchedTwo = false;
            if (i + 1 < text.Length)
            {
                var pair = text.Substring(i, 2);
                if (TwoCharSymbols.Contains(pair))
                {
                    parts.Add(new TemplatePart(TemplatePartKind.Symbol, pair));
                    i += 2;
                    matchedTwo = true;
                }
            }
            if (!matchedTwo)
            {
                parts.Add(new TemplatePart(TemplatePartKind.Symbol, c.ToString()));
                i++;
            }
        }
    }
}

/// <summary>A fully resolved language profile.</summary>
public sealed class LanguageProfile
{
    public string Name { get; set; } = "Default";
    public string? Description { get; set; }
    public string Version { get; set; } = "1.0";
    public BlockStyle BlockStyle { get; set; } = BlockStyle.Brace;
    public string? BaseName { get; set; }
    public Dictionary<string, string> Keywords { get; set; } = new(StringComparer.Ordinal);
    public List<VariableTemplate> MutableTemplates { get; set; } = new();
    public List<VariableTemplate> ImmutableTemplates { get; set; } = new();
    public Dictionary<string, VariableScopeKind> ScopeMappings { get; set; } = new(StringComparer.Ordinal);
    public string? SourcePath { get; set; }
    public bool IsBuiltIn { get; set; }

    public string Keyword(string role)
    {
        if (Keywords.TryGetValue(role, out var word)) return word;
        return KeywordRoles.Defaults.TryGetValue(role, out var fallback) ? fallback : role;
    }

    /// <summary>Returns the configured word operator (and/or/not), or null when word operators are not enabled.</summary>
    public string? OperatorWord(string role) => Keywords.TryGetValue(role, out var word) ? word : null;

    public IEnumerable<VariableTemplate> AllVariableTemplates => MutableTemplates.Concat(ImmutableTemplates);

    public HashSet<string> ReservedWords()
    {
        var reserved = new HashSet<string>(StringComparer.Ordinal);
        foreach (var pair in KeywordRoles.Defaults)
            reserved.Add(Keyword(pair.Key));
        foreach (var op in KeywordRoles.OptionalOperators)
        {
            if (Keywords.TryGetValue(op, out var w)) reserved.Add(w);
        }
        foreach (var template in AllVariableTemplates)
        {
            foreach (var word in template.LiteralWords) reserved.Add(word);
        }
        return reserved;
    }

    public LanguageProfile Clone()
    {
        var copy = new LanguageProfile
        {
            Name = Name,
            Description = Description,
            Version = Version,
            BlockStyle = BlockStyle,
            BaseName = BaseName,
            Keywords = new Dictionary<string, string>(Keywords, StringComparer.Ordinal),
            MutableTemplates = new List<VariableTemplate>(MutableTemplates),
            ImmutableTemplates = new List<VariableTemplate>(ImmutableTemplates),
            ScopeMappings = new Dictionary<string, VariableScopeKind>(ScopeMappings, StringComparer.Ordinal),
            SourcePath = SourcePath,
            IsBuiltIn = IsBuiltIn,
        };
        return copy;
    }

    public string ToLangdef()
    {
        var sb = new StringBuilder();
        var extends = BaseName is not null && Name != "Default" ? $" extends \"{BaseName}\"" : "";
        sb.AppendLine($"profile \"{Name}\"{extends} {{");
        if (!string.IsNullOrWhiteSpace(Description))
            sb.AppendLine($"    description = \"{Escape(Description!)}\"");
        if (Version != "1.0")
            sb.AppendLine($"    version = \"{Escape(Version)}\"");
        sb.AppendLine("    syntax {");
        sb.AppendLine($"        block_style = \"{BlockStyle.ToString().ToLowerInvariant()}\"");
        sb.AppendLine("        variable {");
        WriteTemplates(sb, "mutable", MutableTemplates);
        WriteTemplates(sb, "immutable", ImmutableTemplates);
        if (ScopeMappings.Count > 0)
        {
            sb.AppendLine("            scope {");
            foreach (var scope in ScopeMappings.OrderBy(s => s.Key, StringComparer.Ordinal))
                sb.AppendLine($"                \"{Escape(scope.Key)}\" = \"{(scope.Value == VariableScopeKind.Function ? "function" : "block")}\"");
            sb.AppendLine("            }");
        }
        sb.AppendLine("        }");
        var emittedKeywords = Keywords
            .Where(k => k.Key is not ("and" or "or" or "not"))
            .Where(k => !KeywordRoles.Defaults.TryGetValue(k.Key, out var def) || def != k.Value)
            .OrderBy(k => k.Key, StringComparer.Ordinal)
            .ToList();
        var ops = KeywordRoles.OptionalOperators.Where(op => Keywords.ContainsKey(op)).ToList();
        if (emittedKeywords.Count > 0 || ops.Count > 0)
        {
            sb.AppendLine("        keywords {");
            foreach (var kw in emittedKeywords)
                sb.AppendLine($"            {kw.Key} = \"{Escape(kw.Value)}\"");
            foreach (var op in ops)
                sb.AppendLine($"            {op} = \"{Escape(Keywords[op])}\"");
            sb.AppendLine("        }");
        }
        sb.AppendLine("    }");
        sb.AppendLine("}");
        return sb.ToString();
    }

    private static void WriteTemplates(StringBuilder sb, string name, List<VariableTemplate> templates)
    {
        if (templates.Count == 0)
        {
            sb.AppendLine($"            {name} = []");
            return;
        }
        if (templates.Count == 1)
        {
            sb.AppendLine($"            {name} = \"{Escape(templates[0].Raw)}\"");
            return;
        }
        sb.AppendLine($"            {name} = [");
        foreach (var t in templates)
            sb.AppendLine($"                \"{Escape(t.Raw)}\",");
        sb.AppendLine("            ]");
    }

    private static string Escape(string value) => value.Replace("\\", "\\\\").Replace("\"", "\\\"");
}
