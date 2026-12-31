using Veyra.Core;
using Veyra.Core.Configuration;
using Veyra.Core.Diagnostics;

namespace Veyra.Cli;

/// <summary>One project asset: its key in the embedded archive and its source file on disk.</summary>
public sealed record AssetFile(string Key, string SourcePath);

/// <summary>
/// Discovers and validates project assets configured under <c>[assets]</c>.
/// Directory entries mount their contents at the output root; file entries keep their
/// project-relative path. Development artifacts and source files are never treated as assets.
/// </summary>
public static class AssetManager
{
    /// <summary>Resource prefix used for embedded assets in generated assemblies.</summary>
    public const string ResourcePrefix = "veyra.assets/";

    private static readonly HashSet<string> ExcludedDirectoryNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", ".svn", ".hg", ".veyra", ".vscode", ".zed", ".idea", ".vs",
        "bin", "obj", "build", "publish", "packages", "node_modules", "profiles",
    };

    private static readonly HashSet<string> ExcludedFileNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "veyra.toml", "veyra.lock.json", ".gitignore", ".gitattributes", "Thumbs.db", ".DS_Store",
    };

    public static List<AssetFile> Discover(string projectDirectory, VeyraManifest manifest, DiagnosticBag diagnostics)
    {
        var result = new List<AssetFile>();
        if (!manifest.HasAssets) return result;
        var root = Path.GetFullPath(projectDirectory);
        var sourceRoots = (manifest.Sources.Count > 0 ? manifest.Sources : new List<string> { "." })
            .Select(s => Path.GetFullPath(Path.Combine(root, NormalizeSeparators(s))))
            .ToList();
        var byKey = new Dictionary<string, AssetFile>(StringComparer.OrdinalIgnoreCase);

        void AddAsset(string key, string sourcePath)
        {
            var fullSource = Path.GetFullPath(sourcePath);
            if (byKey.TryGetValue(key, out var existing))
            {
                if (string.Equals(Path.GetFullPath(existing.SourcePath), fullSource, StringComparison.Ordinal))
                    return;
                diagnostics.Error("VEY5453", $"Asset destination '{key}' is produced by more than one source: '{Path.GetRelativePath(root, existing.SourcePath)}' and '{Path.GetRelativePath(root, fullSource)}'. Use unique asset paths.", SourceSpan.Synthetic());
                return;
            }
            var asset = new AssetFile(key, fullSource);
            byKey[key] = asset;
            result.Add(asset);
        }

        foreach (var configured in manifest.AssetDirectories)
        {
            var normalizedConfigured = NormalizeSeparators(configured);
            var relative = normalizedConfigured;
            if (!normalizedConfigured.StartsWith("/", StringComparison.Ordinal) && !normalizedConfigured.Contains(':'))
                relative = normalizedConfigured.TrimEnd('/');
            if (relative.Length == 0) relative = ".";
            if (!TryResolveConfiguredPath(root, relative, out var directory, out var invalidReason))
            {
                diagnostics.Error("VEY5452", $"Invalid asset directory '{configured}': {invalidReason}", SourceSpan.Synthetic());
                continue;
            }
            if (File.Exists(directory))
            {
                diagnostics.Error("VEY5454", $"Asset directory '{configured}' points to a file. Move it to 'assets.files' or change the path.", SourceSpan.Synthetic());
                continue;
            }
            if (!Directory.Exists(directory))
            {
                diagnostics.Error("VEY5450", $"Asset directory '{configured}' was not found in '{root}'. Create the directory or update [assets] directories in {VeyraManifest.FileName}.", SourceSpan.Synthetic());
                continue;
            }
            if (IsDevelopmentPath(relative, sourceRoots, root, isDirectory: true))
            {
                diagnostics.Error("VEY5454", $"Asset directory '{configured}' is a source or development directory. Put assets in a dedicated directory such as 'assets'.", SourceSpan.Synthetic());
                continue;
            }
            try
            {
                foreach (var file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
                {
                    var full = Path.GetFullPath(file);
                    var relToRoot = Path.GetRelativePath(root, full);
                    if (IsExcludedFile(full, relToRoot, sourceRoots, root)) continue;
                    var relToAssetRoot = Path.GetRelativePath(directory, full);
                    var key = NormalizeKey(relToAssetRoot);
                    if (key.Length == 0) continue;
                    AddAsset(key, full);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                diagnostics.Error("VEY5457", $"Cannot read asset directory '{configured}': {ex.Message}", SourceSpan.Synthetic());
            }
        }

        foreach (var configured in manifest.AssetFiles)
        {
            var relative = NormalizeSeparators(configured);
            if (!TryResolveConfiguredPath(root, relative, out var file, out var invalidReason))
            {
                diagnostics.Error("VEY5452", $"Invalid asset file '{configured}': {invalidReason}", SourceSpan.Synthetic());
                continue;
            }
            if (Directory.Exists(file))
            {
                diagnostics.Error("VEY5454", $"Asset file '{configured}' points to a directory. Move it to 'assets.directories' or change the path.", SourceSpan.Synthetic());
                continue;
            }
            if (!File.Exists(file))
            {
                diagnostics.Error("VEY5451", $"Asset file '{configured}' was not found in '{root}'. Create the file or update [assets] files in {VeyraManifest.FileName}.", SourceSpan.Synthetic());
                continue;
            }
            var relToRoot = Path.GetRelativePath(root, file);
            if (IsExcludedFile(file, relToRoot, sourceRoots, root))
            {
                diagnostics.Error("VEY5455", $"Asset file '{configured}' is a source file or development artifact and cannot be included as an asset.", SourceSpan.Synthetic());
                continue;
            }
            AddAsset(NormalizeKey(relToRoot), file);
        }

        result.Sort((a, b) => string.CompareOrdinal(a.Key, b.Key));
        return result;
    }

    private static bool TryResolveConfiguredPath(string root, string relative, out string fullPath, out string reason)
    {
        fullPath = "";
        reason = "";
        if (relative.Length == 0)
        {
            reason = "the path is empty.";
            return false;
        }
        if (Path.IsPathRooted(relative) || relative.Contains(':') || relative.StartsWith("/", StringComparison.Ordinal))
        {
            reason = "paths must be relative to the project directory.";
            return false;
        }
        var segments = relative.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Any(s => s == ".."))
        {
            reason = "paths must stay inside the project directory and must not contain '..'.";
            return false;
        }
        var candidate = Path.GetFullPath(Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar)));
        var rootWithSeparator = root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar;
        if (!candidate.StartsWith(rootWithSeparator, StringComparison.Ordinal) && !string.Equals(candidate, root, StringComparison.Ordinal))
        {
            reason = "the path is outside the project directory.";
            return false;
        }
        fullPath = candidate;
        return true;
    }

    private static bool IsExcludedFile(string fullPath, string relativeToProject, IReadOnlyList<string> sourceRoots, string root)
    {
        var name = Path.GetFileName(fullPath);
        if (name.StartsWith(".", StringComparison.Ordinal) || ExcludedFileNames.Contains(name)) return true;
        if (name.EndsWith(".vey", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".pdb", StringComparison.OrdinalIgnoreCase) ||
            name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)) return true;
        if (IsUnderSourceRoot(Path.GetFullPath(fullPath), sourceRoots)) return true;
        var relative = NormalizeSeparators(relativeToProject);
        var segments = relative.Split('/');
        foreach (var segment in segments[..^1])
        {
            if (segment.StartsWith(".", StringComparison.Ordinal) || ExcludedDirectoryNames.Contains(segment)) return true;
        }
        return false;
    }

    private static bool IsDevelopmentPath(string relative, IReadOnlyList<string> sourceRoots, string root, bool isDirectory)
    {
        if (relative == ".") return false;
        var full = Path.GetFullPath(Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar)));
        if (IsUnderSourceRoot(full, sourceRoots)) return true;
        var segments = NormalizeSeparators(relative).Split('/', StringSplitOptions.RemoveEmptyEntries);
        return segments.Any(s => s.StartsWith(".", StringComparison.Ordinal) || ExcludedDirectoryNames.Contains(s));
    }

    private static bool IsUnderSourceRoot(string fullPath, IReadOnlyList<string> sourceRoots)
    {
        foreach (var sourceRoot in sourceRoots)
        {
            var root = sourceRoot.EndsWith(Path.DirectorySeparatorChar) ? sourceRoot : sourceRoot + Path.DirectorySeparatorChar;
            if (fullPath.StartsWith(root, StringComparison.Ordinal) || string.Equals(fullPath, sourceRoot, StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    private static string NormalizeSeparators(string path) => path.Replace('\\', '/');

    private static string NormalizeKey(string relative)
    {
        var normalized = NormalizeSeparators(relative);
        return normalized.TrimStart('/');
    }

    /// <summary>Copies an asset file to its destination only when the destination is missing or differs.</summary>
    public static bool CopyIfChanged(string sourcePath, string destinationPath)
    {
        var source = new FileInfo(sourcePath);
        if (!source.Exists) return false;
        var destination = new FileInfo(destinationPath);
        if (destination.Exists && destination.Length == source.Length && destination.LastWriteTimeUtc == source.LastWriteTimeUtc)
            return false;
        Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);
        File.Copy(sourcePath, destinationPath, overwrite: true);
        try { File.SetLastWriteTimeUtc(destinationPath, source.LastWriteTimeUtc); } catch { /* best effort */ }
        return true;
    }
}
