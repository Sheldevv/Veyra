using Veyra.Core.Diagnostics;
using System.Text;

namespace Veyra.Core.Configuration;

/// <summary>One key/value entry of a TOML document, with its source location.</summary>
public sealed record TomlEntry(string Table, string Key, object? Value, SourceSpan Span, int Line);

/// <summary>A parsed TOML document (the subset used by Veyra configuration files).</summary>
public sealed class TomlDocument
{
    public List<TomlEntry> Entries { get; } = new();
    public List<string> Errors { get; } = new();
    public List<Diagnostic> Diagnostics { get; } = new();

    public TomlEntry? Find(string table, string key) =>
        Entries.LastOrDefault(e => e.Table == table && e.Key == key);

    public IEnumerable<TomlEntry> InTable(string table) => Entries.Where(e => e.Table == table);

    public string? GetString(string table, string key) => Find(table, key)?.Value as string;

    public bool? GetBool(string table, string key) => Find(table, key)?.Value as bool?;

    /// <summary>Parses a TOML subset: tables, key/value pairs, strings, integers, floats, booleans, and arrays.</summary>
    public static TomlDocument Parse(SourceText source)
    {
        var doc = new TomlDocument();
        var lines = source.Text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var table = "";
        string? pendingKey = null;
        string? pendingTable = null;
        var pendingStart = 0;
        var pendingValue = new StringBuilder();
        var pendingBracketDepth = 0;

        for (var lineIndex = 0; lineIndex < lines.Length; lineIndex++)
        {
            var line = lines[lineIndex];
            var lineNumber = lineIndex + 1;

            if (pendingKey is not null)
            {
                pendingValue.Append('\n').Append(line);
                pendingBracketDepth += BracketDelta(line);
                if (pendingBracketDepth <= 0)
                {
                    FinishEntry(doc, source, pendingTable!, pendingKey, pendingValue.ToString(), pendingStart, lineNumber);
                    pendingKey = null;
                    pendingValue.Clear();
                }
                continue;
            }

            var trimmed = StripComment(line).Trim();
            if (trimmed.Length == 0)
                continue;

            if (trimmed.StartsWith('['))
            {
                if (!trimmed.EndsWith(']') || trimmed.StartsWith("[["))
                {
                    AddError(doc, source, lineNumber, 1, "VEY5101", "Invalid table header.");
                    continue;
                }
                table = UnquoteKey(trimmed[1..^1].Trim());
                if (table.Length == 0)
                    AddError(doc, source, lineNumber, 1, "VEY5101", "Empty table name.");
                continue;
            }

            var equals = FindAssignment(trimmed);
            if (equals < 0)
            {
                AddError(doc, source, lineNumber, 1, "VEY5102", $"Expected 'key = value', found '{trimmed}'.");
                continue;
            }

            var key = UnquoteKey(trimmed[..equals].Trim());
            var valueText = trimmed[(equals + 1)..].Trim();
            if (key.Length == 0)
            {
                AddError(doc, source, lineNumber, 1, "VEY5103", "Missing key before '='.");
                continue;
            }

            pendingTable = table;
            pendingKey = key;
            pendingStart = lineNumber;
            pendingValue.Clear();
            pendingValue.Append(valueText);
            pendingBracketDepth = BracketDelta(valueText);
            if (pendingBracketDepth <= 0)
            {
                FinishEntry(doc, source, pendingTable, pendingKey, pendingValue.ToString(), pendingStart, lineNumber);
                pendingKey = null;
                pendingValue.Clear();
            }
        }

        if (pendingKey is not null)
            AddError(doc, source, pendingStart, 1, "VEY5104", $"Unterminated array for key '{pendingKey}'.");

        return doc;
    }

    private static void FinishEntry(TomlDocument doc, SourceText source, string table, string key, string rawValue, int startLine, int endLine)
    {
        var text = rawValue.Trim();
        var startOffset = GetLineStartOffset(source, startLine);
        var column = 1;
        var span = source.SpanOf(Math.Min(startOffset + column - 1, source.Length), Math.Max(1, text.Length));

        if (!TryParseValue(text, out var value, out var error))
        {
            var diag = new Diagnostic("VEY5105", DiagnosticSeverity.Error, error ?? "Invalid value.", span);
            doc.Diagnostics.Add(diag);
            doc.Errors.Add(diag.Format());
            return;
        }

        doc.Entries.Add(new TomlEntry(table, key, value, span, startLine));
    }

    private static int GetLineStartOffset(SourceText source, int line)
    {
        var currentLine = 1;
        for (var i = 0; i < source.Length; i++)
        {
            if (source.Text[i] == '\n')
            {
                currentLine++;
                if (currentLine == line) return i + 1;
            }
        }
        return line <= 1 ? 0 : source.Length;
    }

    private static void AddError(TomlDocument doc, SourceText source, int line, int column, string code, string message)
    {
        var offset = GetLineStartOffset(source, line) + Math.Max(0, column - 1);
        var span = source.SpanOf(Math.Min(offset, source.Length), 1);
        var diag = new Diagnostic(code, DiagnosticSeverity.Error, message, span);
        doc.Diagnostics.Add(diag);
        doc.Errors.Add(diag.Format());
    }

    private static string StripComment(string line)
    {
        var inString = false;
        var quote = '\0';
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (inString)
            {
                if (c == '\\' && quote == '"') { i++; continue; }
                if (c == quote) inString = false;
            }
            else
            {
                if (c is '"' or '\'')
                {
                    inString = true;
                    quote = c;
                }
                else if (c == '#')
                {
                    return line[..i];
                }
            }
        }
        return line;
    }

    private static int FindAssignment(string text)
    {
        var inString = false;
        var quote = '\0';
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (inString)
            {
                if (c == '\\' && quote == '"') { i++; continue; }
                if (c == quote) inString = false;
            }
            else if (c is '"' or '\'')
            {
                inString = true;
                quote = c;
            }
            else if (c == '=')
            {
                return i;
            }
        }
        return -1;
    }

    private static int BracketDelta(string text)
    {
        var depth = 0;
        var inString = false;
        var quote = '\0';
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (inString)
            {
                if (c == '\\' && quote == '"') { i++; continue; }
                if (c == quote) inString = false;
            }
            else if (c is '"' or '\'')
            {
                inString = true;
                quote = c;
            }
            else if (c == '[') depth++;
            else if (c == ']') depth--;
        }
        return depth;
    }

    private static string UnquoteKey(string key)
    {
        if (key.Length >= 2 && ((key[0] == '"' && key[^1] == '"') || (key[0] == '\'' && key[^1] == '\'')))
            return key[1..^1];
        return key;
    }

    private static bool TryParseValue(string text, out object? value, out string? error)
    {
        value = null;
        error = null;
        if (text.Length == 0)
        {
            error = "Missing value after '='.";
            return false;
        }

        if (text[0] == '"')
        {
            if (text.Length < 2 || text[^1] != '"')
            {
                error = "Unterminated string.";
                return false;
            }
            var sb = new StringBuilder();
            for (var i = 1; i < text.Length - 1; i++)
            {
                var c = text[i];
                if (c == '\\' && i + 1 < text.Length - 1)
                {
                    i++;
                    sb.Append(text[i] switch
                    {
                        'n' => '\n',
                        't' => '\t',
                        'r' => '\r',
                        '\\' => '\\',
                        '"' => '"',
                        _ => text[i],
                    });
                }
                else
                {
                    sb.Append(c);
                }
            }
            var extra = text[^1];
            if (extra != '"')
            {
                error = "Unexpected text after string.";
                return false;
            }
            value = sb.ToString();
            return true;
        }

        if (text[0] == '\'')
        {
            if (text.Length < 2 || text[^1] != '\'')
            {
                error = "Unterminated literal string.";
                return false;
            }
            value = text[1..^1];
            return true;
        }

        if (text == "true") { value = true; return true; }
        if (text == "false") { value = false; return true; }

        if (text[0] == '[')
        {
            if (text[^1] != ']')
            {
                error = "Unterminated array.";
                return false;
            }
            var inner = text[1..^1];
            var items = SplitArrayItems(inner, out var itemError);
            if (itemError is not null)
            {
                error = itemError;
                return false;
            }
            var list = new List<object?>();
            foreach (var item in items)
            {
                if (!TryParseValue(item.Trim(), out var itemValue, out var nestedError))
                {
                    error = nestedError;
                    return false;
                }
                list.Add(itemValue);
            }
            value = list;
            return true;
        }

        var cleaned = text.Replace("_", "");
        if (long.TryParse(cleaned, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var intValue))
        {
            value = intValue;
            return true;
        }
        if (double.TryParse(cleaned, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var doubleValue))
        {
            value = doubleValue;
            return true;
        }

        error = $"Invalid TOML value '{text}'.";
        return false;
    }

    private static List<string> SplitArrayItems(string inner, out string? error)
    {
        error = null;
        var items = new List<string>();
        var sb = new StringBuilder();
        var inString = false;
        var quote = '\0';
        for (var i = 0; i < inner.Length; i++)
        {
            var c = inner[i];
            if (inString)
            {
                sb.Append(c);
                if (c == '\\' && quote == '"' && i + 1 < inner.Length)
                {
                    sb.Append(inner[++i]);
                }
                else if (c == quote)
                {
                    inString = false;
                }
            }
            else if (c is '"' or '\'')
            {
                inString = true;
                quote = c;
                sb.Append(c);
            }
            else if (c == ',')
            {
                var item = sb.ToString().Trim();
                if (item.Length > 0) items.Add(item);
                sb.Clear();
            }
            else
            {
                sb.Append(c);
            }
        }
        if (inString)
        {
            error = "Unterminated string in array.";
            return items;
        }
        var last = sb.ToString().Trim();
        if (last.Length > 0) items.Add(last);
        return items;
    }
}
