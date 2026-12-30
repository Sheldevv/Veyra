namespace Veyra.Core.Diagnostics;

public enum DiagnosticSeverity
{
    Info,
    Warning,
    Error,
}

/// <summary>A compiler diagnostic with a stable code and an original Veyra source location.</summary>
public sealed record Diagnostic(string Code, DiagnosticSeverity Severity, string Message, SourceSpan Span)
{
    public string Format()
    {
        var location = Span.FilePath.Length > 0 ? $"{Span.FilePath}({Span.Line},{Span.Column})" : $"({Span.Line},{Span.Column})";
        var severity = Severity.ToString().ToLowerInvariant();
        return $"{location}: {severity} {Code}: {Message}";
    }

    public override string ToString() => Format();
}

/// <summary>Collects diagnostics during a compiler phase.</summary>
public sealed class DiagnosticBag : IEnumerable<Diagnostic>
{
    private readonly List<Diagnostic> _items = new();

    public IReadOnlyList<Diagnostic> Items => _items;
    public bool HasErrors => _items.Any(d => d.Severity == DiagnosticSeverity.Error);
    public int Count => _items.Count;

    public void Add(Diagnostic diagnostic) => _items.Add(diagnostic);

    public void AddRange(IEnumerable<Diagnostic> diagnostics) => _items.AddRange(diagnostics);

    /// <summary>Removes diagnostics added after a checkpoint (used to discard speculative parse errors).</summary>
    public void Truncate(int count)
    {
        if (count < 0) count = 0;
        if (count < _items.Count)
            _items.RemoveRange(count, _items.Count - count);
    }

    public void Error(string code, string message, SourceSpan span) =>
        _items.Add(new Diagnostic(code, DiagnosticSeverity.Error, message, span));

    public void Warning(string code, string message, SourceSpan span) =>
        _items.Add(new Diagnostic(code, DiagnosticSeverity.Warning, message, span));

    public void Info(string code, string message, SourceSpan span) =>
        _items.Add(new Diagnostic(code, DiagnosticSeverity.Info, message, span));

    public IEnumerator<Diagnostic> GetEnumerator() => _items.GetEnumerator();
    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
}
