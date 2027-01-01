using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Veyra.Core;
using Veyra.Core.Diagnostics;

namespace Veyra.Cli;

/// <summary>Serializable diagnostic stored in the compilation cache.</summary>
public sealed class CachedDiagnostic
{
    public string Code { get; set; } = "";
    public string Severity { get; set; } = "Error";
    public string Message { get; set; } = "";
    public string FilePath { get; set; } = "";
    public int Start { get; set; }
    public int Length { get; set; }
    public int Line { get; set; }
    public int Column { get; set; }

    public static CachedDiagnostic From(Diagnostic d) => new()
    {
        Code = d.Code,
        Severity = d.Severity.ToString(),
        Message = d.Message,
        FilePath = d.Span.FilePath,
        Start = d.Span.Start,
        Length = d.Span.Length,
        Line = d.Span.Line,
        Column = d.Span.Column,
    };

    public Diagnostic ToDiagnostic()
    {
        var severity = Enum.TryParse<DiagnosticSeverity>(Severity, true, out var parsed) ? parsed : DiagnosticSeverity.Error;
        return new Diagnostic(Code, severity, Message, new SourceSpan(FilePath, Start, Length, Line, Column));
    }
}

/// <summary>One cached compilation: the generated C# source (for build/transpile) and diagnostics (for check).</summary>
public sealed class CacheEntry
{
    public int SchemaVersion { get; set; } = 1;
    public string CompilerVersion { get; set; } = "";
    public bool Success { get; set; }
    public string? GeneratedSource { get; set; }
    public List<CachedDiagnostic> Diagnostics { get; set; } = new();
    public Dictionary<string, string> Files { get; set; } = new(StringComparer.Ordinal);
    public bool IsCheck { get; set; }
    public string AssemblyName { get; set; } = "";
}

/// <summary>
/// Content-addressed compilation cache stored under <c>obj/veyra-cache</c>.
/// The key covers compiler/runtime version, manifest, profile and .langdef files, all source files,
/// build configuration and package references, so any input change invalidates the entry.
/// </summary>
public static class CompilationCache
{
    public const string CompilerVersion = "1.2.0";

    public static string CacheDirectory(string projectDirectory) => Path.Combine(projectDirectory, "obj", "veyra-cache");

    /// <summary>Computes the hash of one file's content.</summary>
    public static string HashFile(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            var hash = SHA256.HashData(stream);
            return Convert.ToHexString(hash);
        }
        catch (IOException)
        {
            return "";
        }
    }

    /// <summary>Collects the content hash of every source file in the compilation.</summary>
    public static Dictionary<string, string> HashFiles(IEnumerable<string> files)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var file in files)
        {
            var full = Path.GetFullPath(file);
            result[full] = HashFile(full);
        }
        return result;
    }

    /// <summary>Builds the cache key from every input that can change compilation output.</summary>
    public static string ComputeKey(
        string projectDirectory,
        string manifestPath,
        string profileName,
        string configuration,
        string assemblyName,
        bool isLibrary,
        bool checkOnly,
        string? runtimeAssemblyPath,
        IReadOnlyList<string> references,
        Dictionary<string, string> fileHashes)
    {
        var sb = new StringBuilder();
        sb.Append("compiler=").Append(CompilerVersion).Append('\n');
        sb.Append("manifest=").Append(HashFile(manifestPath)).Append('\n');
        sb.Append("profile=").Append(profileName).Append('\n');
        sb.Append("configuration=").Append(configuration).Append('\n');
        sb.Append("assembly=").Append(assemblyName).Append('\n');
        sb.Append("library=").Append(isLibrary ? "1" : "0").Append('\n');
        sb.Append("mode=").Append(checkOnly ? "check" : "build").Append('\n');
        if (!string.IsNullOrEmpty(runtimeAssemblyPath) && File.Exists(runtimeAssemblyPath))
            sb.Append("runtime=").Append(HashFile(runtimeAssemblyPath)).Append('\n');
        foreach (var reference in references.OrderBy(r => r, StringComparer.Ordinal))
            sb.Append("ref=").Append(reference).Append(':').Append(HashFile(reference)).Append('\n');
        // Language profile definitions (.langdef) and profile overrides can change parsing or formatting.
        var profilesDirectory = Path.Combine(projectDirectory, "profiles");
        if (Directory.Exists(profilesDirectory))
        {
            foreach (var file in Directory.EnumerateFiles(profilesDirectory, "*.langdef", SearchOption.TopDirectoryOnly).OrderBy(f => f, StringComparer.Ordinal))
                sb.Append("langdef=").Append(Path.GetFileName(file)).Append(':').Append(HashFile(file)).Append('\n');
        }
        foreach (var pair in fileHashes.OrderBy(p => p.Key, StringComparer.Ordinal))
            sb.Append("file=").Append(pair.Key).Append(':').Append(pair.Value).Append('\n');
        var bytes = Encoding.UTF8.GetBytes(sb.ToString());
        return Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    }

    public static string EntryPath(string projectDirectory, string key) =>
        Path.Combine(CacheDirectory(projectDirectory), key + ".json");

    public static CacheEntry? TryLoad(string projectDirectory, string key, int schemaVersion = 1)
    {
        var path = EntryPath(projectDirectory, key);
        if (!File.Exists(path)) return null;
        try
        {
            var json = File.ReadAllText(path);
            var entry = JsonSerializer.Deserialize<CacheEntry>(json);
            if (entry is null || entry.SchemaVersion != schemaVersion || entry.CompilerVersion != CompilerVersion) return null;
            if (!entry.Success) return null;
            return entry;
        }
        catch (Exception ex) when (ex is JsonException or IOException or NotSupportedException)
        {
            // A corrupted cache file is a cache miss; compilation rebuilds and replaces it.
            try { File.Delete(path); } catch { /* best effort */ }
            return null;
        }
    }

    public static void Save(string projectDirectory, string key, CacheEntry entry)
    {
        try
        {
            var directory = CacheDirectory(projectDirectory);
            Directory.CreateDirectory(directory);
            entry.SchemaVersion = 1;
            entry.CompilerVersion = CompilerVersion;
            var json = JsonSerializer.Serialize(entry, new JsonSerializerOptions { WriteIndented = false });
            var path = EntryPath(projectDirectory, key);
            var temp = path + ".tmp";
            File.WriteAllText(temp, json);
            File.Move(temp, path, overwrite: true);
        }
        catch (IOException)
        {
            // Cache writes are best effort and never fail a build.
        }
        catch (UnauthorizedAccessException)
        {
            // Cache writes are best effort and never fail a build.
        }
    }

    /// <summary>Counts unchanged and changed files relative to the most recent cached entry.</summary>
    public static (int Changed, int Reused) CompareWithLatest(string projectDirectory, Dictionary<string, string> currentFiles)
    {
        var directory = CacheDirectory(projectDirectory);
        if (!Directory.Exists(directory)) return (currentFiles.Count, 0);
        CacheEntry? latest = null;
        var latestTime = DateTime.MinValue;
        try
        {
            foreach (var file in Directory.EnumerateFiles(directory, "*.json"))
            {
                if (latest is null || File.GetLastWriteTimeUtc(file) > latestTime)
                {
                    var entry = JsonSerializer.Deserialize<CacheEntry>(File.ReadAllText(file));
                    if (entry is null) continue;
                    latest = entry;
                    latestTime = File.GetLastWriteTimeUtc(file);
                }
            }
        }
        catch (Exception ex) when (ex is JsonException or IOException or NotSupportedException)
        {
            return (currentFiles.Count, 0);
        }
        if (latest is null) return (currentFiles.Count, 0);
        var changed = 0;
        var reused = 0;
        foreach (var pair in currentFiles)
        {
            if (latest.Files.TryGetValue(pair.Key, out var oldHash) && oldHash == pair.Value) reused++;
            else changed++;
        }
        return (changed, reused);
    }

}
