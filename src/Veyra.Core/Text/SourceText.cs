namespace Veyra.Core;

/// <summary>An immutable source file with precomputed line starts.</summary>
public sealed class SourceText
{
    private readonly int[] _lineStarts;

    public string FilePath { get; }
    public string Text { get; }
    public int Length => Text.Length;

    public SourceText(string text, string filePath = "")
    {
        Text = text ?? throw new ArgumentNullException(nameof(text));
        FilePath = filePath ?? "";
        var starts = new List<int> { 0 };
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\n')
                starts.Add(i + 1);
            else if (text[i] == '\r')
            {
                if (i + 1 < text.Length && text[i + 1] == '\n')
                    i++;
                starts.Add(i + 1);
            }
        }
        _lineStarts = starts.ToArray();
    }

    public int LineCount => _lineStarts.Length;

    /// <summary>Returns the 1-based line and column for a zero-based offset.</summary>
    public (int Line, int Column) GetLineColumn(int offset)
    {
        if (offset < 0) offset = 0;
        if (offset > Text.Length) offset = Text.Length;
        var index = Array.BinarySearch(_lineStarts, offset);
        if (index < 0)
            index = ~index - 1;
        if (index < 0) index = 0;
        return (index + 1, offset - _lineStarts[index] + 1);
    }

    public string GetLineText(int line)
    {
        if (line < 1 || line > _lineStarts.Length)
            return "";
        var start = _lineStarts[line - 1];
        var end = line < _lineStarts.Length ? _lineStarts[line] : Text.Length;
        return Text[start..end].TrimEnd('\r', '\n');
    }

    public SourceSpan SpanOf(int start, int length)
    {
        var (line, column) = GetLineColumn(start);
        return new SourceSpan(FilePath, start, length, line, column);
    }

    public SourceSpan WholeSpan() => SpanOf(0, Text.Length);
}
