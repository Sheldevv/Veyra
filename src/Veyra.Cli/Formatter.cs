using System.Text;
using Veyra.Profiles;

namespace Veyra.Cli;

/// <summary>
/// Profile-aware source formatter. Brace profiles get normalized indentation and whitespace;
/// layout and keyword profiles keep their significant indentation intact and only normalize
/// whitespace, line endings and the final newline. Multiline string literals ("""...""") are
/// always preserved verbatim so their content and dedentation never change.
/// </summary>
public sealed class VeyraFormatter
{
    private readonly LanguageProfile _profile;

    public VeyraFormatter(LanguageProfile profile) => _profile = profile;

    public string Format(string text)
    {
        var normalized = text.Replace("\r\n", "\n").Replace('\r', '\n');
        var lines = normalized.Split('\n').ToList();
        while (lines.Count > 0 && lines[^1].Length == 0) lines.RemoveAt(lines.Count - 1);
        var output = new List<string>();
        var inMultiline = false;
        var depth = 0;
        var blankRun = 0;
        var braceProfile = _profile.BlockStyle == BlockStyle.Brace;

        foreach (var rawLine in lines)
        {
            if (inMultiline)
            {
                // Copy lines inside a multiline string byte-for-byte; they are part of the value.
                output.Add(rawLine);
                if (ContainsClosingTriple(rawLine)) inMultiline = false;
                continue;
            }

            var triple = FindOpeningTriple(rawLine);
            var opensMultiline = triple >= 0 && !HasClosingTripleAfter(rawLine, triple + 3);

            if (opensMultiline)
            {
                blankRun = 0;
                if (braceProfile)
                {
                    var before = rawLine[..triple];
                    var prefix = before.TrimEnd();
                    var gap = before.Length > prefix.Length ? " " : "";
                    var trimmedPrefix = prefix.TrimStart();
                    var leadingClosers = CountLeadingClosers(trimmedPrefix);
                    var lineDepth = Math.Max(0, depth - leadingClosers);
                    output.Add(new string(' ', lineDepth * 4) + trimmedPrefix + gap + rawLine[triple..]);
                    var (opens, closes) = CountBracesOutsideStringsAndComments(trimmedPrefix);
                    depth = Math.Max(0, depth + opens - closes);
                }
                else
                {
                    // Keep leading whitespace and the original spacing before the opener.
                    output.Add(rawLine);
                }
                inMultiline = true;
                continue;
            }

            if (braceProfile)
            {
                var line = rawLine.TrimEnd();
                var trimmed = line.Trim();
                if (trimmed.Length == 0)
                {
                    blankRun++;
                    if (blankRun <= 1 && output.Count > 0) output.Add("");
                    continue;
                }
                blankRun = 0;
                var leadingClosers = CountLeadingClosers(trimmed);
                var lineDepth = Math.Max(0, depth - leadingClosers);
                output.Add(new string(' ', lineDepth * 4) + trimmed);
                var (opens, closes) = CountBracesOutsideStringsAndComments(trimmed);
                depth = Math.Max(0, depth + opens - closes);
            }
            else
            {
                // Indentation is significant: keep leading whitespace, strip trailing whitespace, collapse blank runs.
                var line = rawLine.TrimEnd();
                if (line.Trim().Length == 0)
                {
                    blankRun++;
                    if (blankRun <= 1 && output.Count > 0) output.Add("");
                    continue;
                }
                blankRun = 0;
                output.Add(line);
            }
        }
        while (output.Count > 0 && output[^1].Length == 0) output.RemoveAt(output.Count - 1);
        return string.Join("\n", output) + "\n";
    }

    private static int CountLeadingClosers(string trimmed)
    {
        var count = 0;
        foreach (var c in trimmed)
        {
            if (c == '}') count++;
            else if (!char.IsWhiteSpace(c)) break;
        }
        return count;
    }

    /// <summary>Index of a multiline string opener (""" outside strings and comments), or -1.</summary>
    private static int FindOpeningTriple(string line)
    {
        var inString = false;
        var inChar = false;
        var inInterpolated = false;
        var escaped = false;
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (inString || inChar || inInterpolated)
            {
                if (escaped) { escaped = false; continue; }
                if (c == '\\') { escaped = true; continue; }
                if (inString && c == '"') inString = false;
                else if (inChar && c == '\'') inChar = false;
                else if (inInterpolated && c == '`') inInterpolated = false;
                continue;
            }
            if (c == '/' && i + 1 < line.Length && line[i + 1] == '/') break;
            if (c == '#') break;
            if (c == '"')
            {
                if (i + 2 < line.Length && line[i + 1] == '"' && line[i + 2] == '"') return i;
                inString = true;
                continue;
            }
            if (c == '\'') { inChar = true; continue; }
            if (c == '`') { inInterpolated = true; continue; }
        }
        return -1;
    }

    private static bool HasClosingTripleAfter(string line, int start)
    {
        for (var i = start; i + 2 < line.Length; i++)
        {
            if (line[i] == '\\') { i++; continue; }
            if (line[i] == '"' && line[i + 1] == '"' && line[i + 2] == '"') return true;
        }
        return false;
    }

    private static bool ContainsClosingTriple(string line)
    {
        for (var i = 0; i + 2 < line.Length; i++)
        {
            if (line[i] == '\\') { i++; continue; }
            if (line[i] == '"' && line[i + 1] == '"' && line[i + 2] == '"') return true;
        }
        return false;
    }

    private static (int Opens, int Closes) CountBracesOutsideStringsAndComments(string line)
    {
        var opens = 0;
        var closes = 0;
        var inString = false;
        var inChar = false;
        var inInterpolated = false;
        var escaped = false;
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (inString || inChar || inInterpolated)
            {
                if (escaped) { escaped = false; continue; }
                if (c == '\\') { escaped = true; continue; }
                if (inString && c == '"') inString = false;
                else if (inChar && c == '\'') inChar = false;
                else if (inInterpolated && c == '`') inInterpolated = false;
                continue;
            }
            if (c == '/' && i + 1 < line.Length && line[i + 1] == '/') break;
            if (c == '#') break;
            if (c == '"')
            {
                if (i + 2 < line.Length && line[i + 1] == '"' && line[i + 2] == '"')
                {
                    // Closing delimiter of a single-line multiline string: skip to it.
                    i += 3;
                    while (i + 2 < line.Length)
                    {
                        if (line[i] == '"' && line[i + 1] == '"' && line[i + 2] == '"') { i += 2; break; }
                        i++;
                    }
                    continue;
                }
                inString = true;
                continue;
            }
            if (c == '\'') { inChar = true; continue; }
            if (c == '`') { inInterpolated = true; continue; }
            if (c == '{') opens++;
            else if (c == '}') closes++;
        }
        return (opens, closes);
    }
}
