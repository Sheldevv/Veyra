namespace Veyra.Core;

/// <summary>A half-open source range with 1-based line/column for its start.</summary>
public readonly record struct SourceSpan(string FilePath, int Start, int Length, int Line, int Column)
{
    public int End => Start + Length;

    public static SourceSpan Synthetic(string text = "") => new("<synthetic>", 0, text.Length, 1, 1);

    public static SourceSpan Combine(SourceSpan a, SourceSpan b)
    {
        if (a.FilePath != b.FilePath)
            return a.Length >= b.Length ? a : b;
        var start = Math.Min(a.Start, b.Start);
        var end = Math.Max(a.End, b.End);
        return a.Start <= b.Start
            ? new SourceSpan(a.FilePath, start, Math.Max(0, end - start), a.Line, a.Column)
            : new SourceSpan(b.FilePath, start, Math.Max(0, end - start), b.Line, b.Column);
    }

    public static SourceSpan FromBounds(SourceSpan first, SourceSpan last) => Combine(first, last);

    public override string ToString() => FilePath.Length > 0 ? $"{FilePath}({Line},{Column})" : $"({Line},{Column})";
}
