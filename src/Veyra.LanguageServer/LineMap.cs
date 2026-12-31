using Veyra.Core;

namespace Veyra.LanguageServer;

public sealed record LspPosition(int Line, int Character);

public sealed record LspRange(LspPosition Start, LspPosition End);

public sealed record LspLocation(string Uri, LspRange Range);

public sealed record LspTextEdit(LspRange Range, string NewText);

/// <summary>Maps between UTF-16 offsets and zero-based LSP line/character positions.</summary>
public sealed class LineMap
{
    private readonly int[] _lineStarts;

    public string Text { get; }

    public LineMap(string text)
    {
        Text = text ?? "";
        var starts = new List<int> { 0 };
        for (var i = 0; i < Text.Length; i++)
        {
            if (Text[i] == '\n')
            {
                starts.Add(i + 1);
            }
            else if (Text[i] == '\r')
            {
                if (i + 1 < Text.Length && Text[i + 1] == '\n') i++;
                starts.Add(i + 1);
            }
        }
        _lineStarts = starts.ToArray();
    }

    public int LineCount => _lineStarts.Length;

    public int LineStart(int line)
    {
        if (line < 0) return 0;
        if (line >= _lineStarts.Length) return Text.Length;
        return _lineStarts[line];
    }

    public int LineEnd(int line)
    {
        if (line < 0) return 0;
        if (line >= _lineStarts.Length) return Text.Length;
        var end = line + 1 < _lineStarts.Length ? _lineStarts[line + 1] : Text.Length;
        while (end > _lineStarts[line] && (Text[end - 1] == '\n' || Text[end - 1] == '\r')) end--;
        return end;
    }

    public int OffsetOf(int line, int character)
    {
        if (line < 0) return 0;
        if (line >= _lineStarts.Length) return Text.Length;
        var start = _lineStarts[line];
        var end = line + 1 < _lineStarts.Length ? _lineStarts[line + 1] : Text.Length;
        var offset = start + Math.Max(0, character);
        return Math.Clamp(offset, start, end);
    }

    public int OffsetOf(LspPosition position) => OffsetOf(position.Line, position.Character);

    public LspPosition PositionOf(int offset)
    {
        offset = Math.Clamp(offset, 0, Text.Length);
        var index = Array.BinarySearch(_lineStarts, offset);
        if (index < 0) index = ~index - 1;
        if (index < 0) index = 0;
        return new LspPosition(index, offset - _lineStarts[index]);
    }

    public LspRange RangeOf(int start, int length)
    {
        if (start < 0) start = 0;
        if (start > Text.Length) start = Text.Length;
        var end = Math.Clamp(start + Math.Max(0, length), start, Text.Length);
        return new LspRange(PositionOf(start), PositionOf(end));
    }

    public LspRange RangeOf(SourceSpan span) => RangeOf(span.Start, span.Length);

    public (string Text, LineMap Map) Apply(LspRange range, string newText)
    {
        var start = OffsetOf(range.Start);
        var end = OffsetOf(range.End);
        if (end < start) (start, end) = (end, start);
        var updated = Text[..start] + newText + Text[end..];
        return (updated, new LineMap(updated));
    }
}
