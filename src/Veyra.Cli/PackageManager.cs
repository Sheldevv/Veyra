using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Veyra.Core;
using Veyra.Core.Diagnostics;

namespace Veyra.Cli;

public sealed class PackageLockEntry
{
    public string Version { get; set; } = "";
    public string Sha256 { get; set; } = "";
    /// <summary>Assembly paths relative to the project directory.</summary>
    public List<string> Assemblies { get; set; } = new();
    /// <summary>Native runtime asset paths relative to the project directory (for example <c>runtimes/linux-x64/native/libraylib.so</c>).</summary>
    public List<string> NativeAssets { get; set; } = new();
}

public sealed class PackageLock
{
    public int Version { get; set; } = 1;
    /// <summary>Target framework used to select compile-time and runtime assemblies.</summary>
    public string? TargetFramework { get; set; }
    /// <summary>Direct dependency constraints from <c>veyra.toml</c>, used to detect manifest changes.</summary>
    public Dictionary<string, string> DirectDependencies { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, PackageLockEntry> Packages { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>Result of resolving a project's package dependencies for the compiler and language server.</summary>
public sealed class DependencyResolution
{
    public List<string> References { get; init; } = new();
    public List<Diagnostic> Diagnostics { get; init; } = new();
    public string Fingerprint { get; init; } = "";
    public bool HasErrors => Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error);
}

/// <summary>
/// NuGet-compatible package management for Veyra projects. Packages are restored from
/// veyra.toml sources (local directories or the NuGet v3 flat-container API), pinned in
/// veyra.lock.json and referenced as .NET assemblies during compilation and language-server analysis.
/// </summary>
public static class PackageManager
{
    public const string LockFileName = "veyra.lock.json";
    public const string PackagesDirectoryName = "packages";
    private const string NuGetFlatContainer = "https://api.nuget.org/v3-flatcontainer/";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private static readonly object CacheGate = new();
    private static readonly Dictionary<string, CachedResolution> ResolutionCache = new(StringComparer.Ordinal);
    private const int MaxCachedProjects = 32;
    private static readonly TimeSpan FailedRestoreRetryDelay = TimeSpan.FromSeconds(5);

    private sealed record CachedResolution(string StateKey, DependencyResolution Resolution, DateTime RecordedAt, bool Failed);

    private sealed record PackageRequest(string Id, string Constraint, bool Direct);

    private sealed record PackageDependency(string Id, string Constraint);

    public static PackageLock? LoadLock(string projectDirectory)
    {
        var path = Path.Combine(projectDirectory, LockFileName);
        if (!File.Exists(path)) return null;
        try
        {
            var lockFile = JsonSerializer.Deserialize<PackageLock>(File.ReadAllText(path), JsonOptions);
            if (lockFile is null) return null;
            lockFile.Packages = new Dictionary<string, PackageLockEntry>(lockFile.Packages ?? new(), StringComparer.OrdinalIgnoreCase);
            lockFile.DirectDependencies = new Dictionary<string, string>(lockFile.DirectDependencies ?? new(), StringComparer.OrdinalIgnoreCase);
            return lockFile;
        }
        catch
        {
            return null;
        }
    }

    public static void SaveLock(string projectDirectory, PackageLock lockFile)
    {
        File.WriteAllText(Path.Combine(projectDirectory, LockFileName), JsonSerializer.Serialize(lockFile, JsonOptions) + "\n");
        InvalidateCache(projectDirectory);
    }

    public static void InvalidateCache(string? projectDirectory = null)
    {
        lock (CacheGate)
        {
            if (projectDirectory is null)
            {
                ResolutionCache.Clear();
                return;
            }
            ResolutionCache.Remove(NormalizeDirectory(projectDirectory));
        }
    }

    /// <summary>
    /// Resolves dependencies for the language server without touching any editor state.
    /// Diagnostics include manifest restore failures and missing restored files.
    /// </summary>
    public static DependencyResolution ResolveForProject(string projectDirectory, Veyra.Core.Configuration.VeyraManifest manifest, bool force = false)
        => ResolveCore(projectDirectory, manifest, force);

    public static List<string> RestoreIfNeeded(string projectDirectory, Veyra.Core.Configuration.VeyraManifest manifest, DiagnosticBag diagnostics, bool force = false)
    {
        var resolution = ResolveCore(projectDirectory, manifest, force);
        foreach (var diagnostic in resolution.Diagnostics)
            diagnostics.Add(diagnostic);
        return resolution.References.ToList();
    }

    private static DependencyResolution ResolveCore(string projectDirectory, Veyra.Core.Configuration.VeyraManifest manifest, bool force)
    {
        var directory = NormalizeDirectory(projectDirectory);
        var manifestStamp = BuildManifestStamp(directory, manifest);
        var existingLock = LoadLock(directory);
        var stateKey = BuildStateKey(directory, manifestStamp, existingLock);

        if (!force)
        {
            CachedResolution? cached;
            lock (CacheGate)
            {
                ResolutionCache.TryGetValue(directory, out cached);
            }
            if (cached is not null && cached.StateKey == stateKey &&
                (!cached.Failed || DateTime.UtcNow - cached.RecordedAt < FailedRestoreRetryDelay))
            {
                return cached.Resolution;
            }
        }

        var bag = new DiagnosticBag();
        List<string> references;
        if (force || NeedsRestore(directory, manifest, existingLock))
            references = RestoreCore(directory, manifest, bag, update: force);
        else
            references = CollectAssemblies(directory, existingLock!, bag);

        var refreshedLock = LoadLock(directory);
        var newStateKey = BuildStateKey(directory, manifestStamp, refreshedLock);
        var resolution = new DependencyResolution
        {
            References = references,
            Diagnostics = bag.Items.ToList(),
            Fingerprint = newStateKey,
        };
        lock (CacheGate)
        {
            if (ResolutionCache.Count >= MaxCachedProjects && !ResolutionCache.ContainsKey(directory))
                ResolutionCache.Clear();
            ResolutionCache[directory] = new CachedResolution(newStateKey, resolution, DateTime.UtcNow, bag.HasErrors);
        }
        return resolution;
    }

    private static string NormalizeDirectory(string projectDirectory)
    {
        try { return Path.GetFullPath(projectDirectory); }
        catch { return projectDirectory; }
    }

    private static string BuildManifestStamp(string projectDirectory, Veyra.Core.Configuration.VeyraManifest manifest)
    {
        var sb = new StringBuilder();
        sb.Append(manifest.TargetFramework).Append('|');
        foreach (var dependency in manifest.Dependencies.OrderBy(d => d.Key, StringComparer.OrdinalIgnoreCase))
            sb.Append(dependency.Key).Append('=').Append(dependency.Value).Append(';');
        sb.Append('|');
        foreach (var source in manifest.PackageSources.OrderBy(s => s.Key, StringComparer.OrdinalIgnoreCase))
            sb.Append(source.Key).Append('=').Append(source.Value).Append(';');
        var manifestPath = Path.Combine(projectDirectory, Veyra.Core.Configuration.VeyraManifest.FileName);
        if (File.Exists(manifestPath))
        {
            var info = new FileInfo(manifestPath);
            sb.Append('|').Append(info.Length).Append(':').Append(info.LastWriteTimeUtc.Ticks);
        }
        return sb.ToString();
    }

    private static string BuildStateKey(string projectDirectory, string manifestStamp, PackageLock? lockFile)
    {
        var sb = new StringBuilder(manifestStamp);
        if (lockFile is null)
        {
            sb.Append("|lock:none");
            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())));
        }
        var lockPath = Path.Combine(projectDirectory, LockFileName);
        sb.Append("|lock:").Append(lockFile.TargetFramework ?? "");
        if (File.Exists(lockPath))
        {
            var info = new FileInfo(lockPath);
            sb.Append(':').Append(info.Length).Append(':').Append(info.LastWriteTimeUtc.Ticks);
        }
        foreach (var dependency in (lockFile.DirectDependencies ?? new()).OrderBy(d => d.Key, StringComparer.OrdinalIgnoreCase))
            sb.Append("|d:").Append(dependency.Key).Append('=').Append(dependency.Value);
        foreach (var package in lockFile.Packages.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
        {
            sb.Append("|p:").Append(package.Key).Append('@').Append(package.Value.Version).Append(':').Append(package.Value.Sha256);
            foreach (var relative in package.Value.Assemblies.Concat(package.Value.NativeAssets))
            {
                var full = Path.Combine(projectDirectory, relative.Replace('/', Path.DirectorySeparatorChar));
                if (File.Exists(full))
                {
                    var info = new FileInfo(full);
                    sb.Append('|').Append(relative).Append('=').Append(info.Length).Append(':').Append(info.LastWriteTimeUtc.Ticks);
                }
                else
                {
                    sb.Append('|').Append(relative).Append("=missing");
                }
            }
        }
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())));
    }

    private static bool NeedsRestore(string projectDirectory, Veyra.Core.Configuration.VeyraManifest manifest, PackageLock? lockFile)
    {
        if (lockFile is null) return true;
        if (!string.Equals(lockFile.TargetFramework, manifest.TargetFramework, StringComparison.OrdinalIgnoreCase)) return true;
        var direct = lockFile.DirectDependencies ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (direct.Count != manifest.Dependencies.Count) return true;
        foreach (var dependency in manifest.Dependencies)
        {
            var match = direct.FirstOrDefault(d => d.Key.Equals(dependency.Key, StringComparison.OrdinalIgnoreCase));
            if (match.Key is null || !string.Equals(match.Value, dependency.Value, StringComparison.Ordinal)) return true;
            if (!lockFile.Packages.TryGetValue(dependency.Key, out var entry)) return true;
            if (!VersionSatisfies(entry.Version, dependency.Value, bareIsExact: true)) return true;
            if (!EntryFilesExist(projectDirectory, entry)) return true;
        }
        return false;
    }

    private static bool EntryFilesExist(string projectDirectory, PackageLockEntry entry)
    {
        foreach (var assembly in entry.Assemblies)
        {
            if (!File.Exists(Path.Combine(projectDirectory, assembly.Replace('/', Path.DirectorySeparatorChar)))) return false;
        }
        foreach (var asset in entry.NativeAssets)
        {
            if (!File.Exists(Path.Combine(projectDirectory, asset.Replace('/', Path.DirectorySeparatorChar)))) return false;
        }
        return true;
    }

    public static List<string> Restore(string projectDirectory, Veyra.Core.Configuration.VeyraManifest manifest, DiagnosticBag diagnostics, bool update = false)
        => RestoreCore(NormalizeDirectory(projectDirectory), manifest, diagnostics, update);

    private static List<string> RestoreCore(string projectDirectory, Veyra.Core.Configuration.VeyraManifest manifest, DiagnosticBag diagnostics, bool update)
    {
        InvalidateCache(projectDirectory);
        var previous = LoadLock(projectDirectory);
        var targetFramework = string.IsNullOrWhiteSpace(manifest.TargetFramework) ? "net10.0" : manifest.TargetFramework;
        var result = new PackageLock { TargetFramework = targetFramework };
        foreach (var dependency in manifest.Dependencies)
            result.DirectDependencies[dependency.Key] = dependency.Value;

        var resolved = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var pending = new Queue<PackageRequest>();
        foreach (var dependency in manifest.Dependencies.OrderBy(d => d.Key, StringComparer.OrdinalIgnoreCase))
            pending.Enqueue(new PackageRequest(dependency.Key, dependency.Value, Direct: true));

        var processed = 0;
        while (pending.Count > 0 && processed++ < 1024)
        {
            var request = pending.Dequeue();
            if (resolved.TryGetValue(request.Id, out var existingVersion))
            {
                if (!VersionSatisfies(existingVersion, request.Constraint, bareIsExact: request.Direct))
                {
                    diagnostics.Warning("VEY5404",
                        $"Package '{request.Id}' version {existingVersion} does not satisfy the requested range '{request.Constraint}'. Use an explicit version in {Veyra.Core.Configuration.VeyraManifest.FileName} if needed.",
                        SourceSpan.Synthetic());
                }
                continue;
            }
            PackageLockEntry? entry;
            string? version;
            try
            {
                (version, entry) = ResolvePackage(projectDirectory, manifest, request, previous, update, diagnostics);
            }
            catch (Exception ex)
            {
                diagnostics.Error("VEY5401", $"Failed to restore package '{request.Id}': {ex.Message}", SourceSpan.Synthetic());
                continue;
            }
            if (version is null || entry is null) continue;
            result.Packages[request.Id] = entry;
            resolved[request.Id] = version;
            var packageDirectory = PackageDirectory(projectDirectory, request.Id, version);
            foreach (var dependency in ReadPackageDependencies(packageDirectory, targetFramework))
            {
                if (dependency.Id.Equals(request.Id, StringComparison.OrdinalIgnoreCase)) continue;
                pending.Enqueue(new PackageRequest(dependency.Id, dependency.Constraint, Direct: false));
            }
        }

        if (!diagnostics.HasErrors) SaveLock(projectDirectory, result);
        return CollectAssemblies(projectDirectory, result, diagnostics);
    }

    private static (string? Version, PackageLockEntry? Entry) ResolvePackage(
        string projectDirectory,
        Veyra.Core.Configuration.VeyraManifest manifest,
        PackageRequest request,
        PackageLock? previous,
        bool update,
        DiagnosticBag diagnostics)
    {
        var targetFramework = string.IsNullOrWhiteSpace(manifest.TargetFramework) ? "net10.0" : manifest.TargetFramework;
        if (!update && previous is not null &&
            previous.Packages.TryGetValue(request.Id, out var previousEntry) &&
            VersionSatisfies(previousEntry.Version, request.Constraint, bareIsExact: request.Direct) &&
            (string.IsNullOrEmpty(previous.TargetFramework) || string.Equals(previous.TargetFramework, targetFramework, StringComparison.OrdinalIgnoreCase)) &&
            EntryFilesExist(projectDirectory, previousEntry))
        {
            return (previousEntry.Version, CloneEntry(previousEntry));
        }

        var versions = CandidateVersions(projectDirectory, manifest, request.Id)
            .Where(v => VersionSatisfies(v, request.Constraint, bareIsExact: request.Direct))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(v => v, Comparer<string>.Create(CompareVersions))
            .ToList();
        if (request.Direct && TryGetExactVersion(request.Constraint, out var exact) &&
            !versions.Contains(exact, StringComparer.OrdinalIgnoreCase))
        {
            versions.Insert(0, exact);
        }

        foreach (var version in versions)
        {
            var entry = TryInstallVersion(projectDirectory, manifest, request.Id, version, targetFramework, previous, update);
            if (entry is not null) return (version, entry);
        }

        var sources = ResolveSources(projectDirectory, manifest);
        var location = string.Join(", ", sources);
        diagnostics.Error("VEY5402",
            $"Package '{request.Id}'{(request.Constraint == "*" ? "" : " " + request.Constraint)} was not found in the configured package sources: {location}. Check veyra.toml and run 'veyra restore'.",
            SourceSpan.Synthetic());
        diagnostics.Error("VEY5405",
            "Restored package assemblies are unavailable to the compiler and language server. Run 'veyra restore' and reopen the project after fixing package restore errors.",
            SourceSpan.Synthetic());
        return (null, null);
    }

    private static PackageLockEntry CloneEntry(PackageLockEntry entry) => new()
    {
        Version = entry.Version,
        Sha256 = entry.Sha256,
        Assemblies = new List<string>(entry.Assemblies),
        NativeAssets = new List<string>(entry.NativeAssets),
    };

    private static PackageLockEntry? TryInstallVersion(
        string projectDirectory,
        Veyra.Core.Configuration.VeyraManifest manifest,
        string id,
        string version,
        string targetFramework,
        PackageLock? previous,
        bool update)
    {
        if (!update && previous is not null && previous.Packages.TryGetValue(id, out var previousEntry) &&
            previousEntry.Version.Equals(version, StringComparison.OrdinalIgnoreCase) &&
            EntryFilesExist(projectDirectory, previousEntry) &&
            (string.IsNullOrEmpty(previous.TargetFramework) || string.Equals(previous.TargetFramework, targetFramework, StringComparison.OrdinalIgnoreCase)))
        {
            return CloneEntry(previousEntry);
        }

        var targetDirectory = PackageDirectory(projectDirectory, id, version);
        if (update && Directory.Exists(targetDirectory))
        {
            Directory.Delete(targetDirectory, recursive: true);
        }
        if (!Directory.Exists(targetDirectory) || !IsExtractedPackage(targetDirectory))
        {
            foreach (var source in ResolveSources(projectDirectory, manifest))
            {
                if (TryInstallFromSource(projectDirectory, source, id, version, targetFramework, out var entry))
                    return entry;
            }
            if (TryInstallFromCache(projectDirectory, id, version, targetFramework, out var cachedEntry))
                return cachedEntry;
            return null;
        }

        // The package is already extracted under packages/. Re-select assets for the current
        // target framework (for example after changing target_framework without a network restore).
        var selectedEntry = BuildEntryFromDirectory(projectDirectory, targetDirectory, version, previous, targetFramework);
        return selectedEntry.Assemblies.Count > 0 || File.Exists(FindNuspec(targetDirectory) ?? "") ? selectedEntry : null;
    }

    private static bool IsExtractedPackage(string packageDirectory)
    {
        return FindNuspec(packageDirectory) is not null ||
               Directory.Exists(Path.Combine(packageDirectory, "lib")) ||
               Directory.Exists(Path.Combine(packageDirectory, "ref")) ||
               Directory.Exists(Path.Combine(packageDirectory, "runtimes")) ||
               Directory.EnumerateFiles(packageDirectory, "*.dll", SearchOption.TopDirectoryOnly).Any();
    }

    private static PackageLockEntry BuildEntryFromDirectory(
        string projectDirectory,
        string packageDirectory,
        string version,
        PackageLock? previous,
        string targetFramework)
    {
        var entry = new PackageLockEntry { Version = version };
        if (previous is not null && previous.Packages.TryGetValue(Path.GetFileName(Path.GetDirectoryName(packageDirectory)!) ?? "", out var previousEntry) &&
            previousEntry.Version.Equals(version, StringComparison.OrdinalIgnoreCase))
        {
            entry = CloneEntry(previousEntry);
        }
        var assemblies = SelectPackageAssemblies(packageDirectory, targetFramework, SdkBuild.CurrentHostRuntime());
        entry.Version = version;
        entry.Assemblies = assemblies.Select(a => Path.GetRelativePath(projectDirectory, a).Replace('\\', '/')).ToList();
        entry.NativeAssets = CollectNativeAssetsRelative(projectDirectory, packageDirectory);
        return entry;
    }

    private static List<string> ResolveSources(string projectDirectory, Veyra.Core.Configuration.VeyraManifest manifest)
    {
        if (manifest.PackageSources.Count == 0) return new List<string> { NuGetFlatContainer };
        return manifest.PackageSources
            .OrderBy(s => s.Key, StringComparer.OrdinalIgnoreCase)
            .Select(s => ResolveSourcePath(projectDirectory, s.Value))
            .ToList();
    }

    private static string ResolveSourcePath(string projectDirectory, string source)
    {
        if (source.StartsWith("http", StringComparison.OrdinalIgnoreCase) || Path.IsPathRooted(source)) return source;
        return Path.GetFullPath(Path.Combine(projectDirectory, source));
    }

    private static string PackageDirectory(string projectDirectory, string id, string version)
        => Path.Combine(projectDirectory, PackagesDirectoryName, id.ToLowerInvariant(), version);

    private static IEnumerable<string> CandidateVersions(string projectDirectory, Veyra.Core.Configuration.VeyraManifest manifest, string id)
    {
        foreach (var source in ResolveSources(projectDirectory, manifest))
        {
            foreach (var version in ListVersions(source, id)) yield return version;
        }
        foreach (var version in ListCachedVersions(id)) yield return version;
    }

    /// <summary>Compares two package versions using numeric components and prerelease rules.</summary>
    public static int CompareVersions(string left, string right)
    {
        static (string[] Numbers, string PreRelease) Split(string version)
        {
            var trimmed = version.Trim();
            if (trimmed.StartsWith("v", StringComparison.OrdinalIgnoreCase)) trimmed = trimmed[1..];
            var metadata = trimmed.IndexOf('+');
            if (metadata >= 0) trimmed = trimmed[..metadata];
            var dash = trimmed.IndexOf('-');
            var pre = dash >= 0 ? trimmed[(dash + 1)..] : "";
            var main = dash >= 0 ? trimmed[..dash] : trimmed;
            return (main.Split('.'), pre);
        }

        var a = Split(left);
        var b = Split(right);
        var length = Math.Max(a.Numbers.Length, b.Numbers.Length);
        for (var i = 0; i < length; i++)
        {
            var an = i < a.Numbers.Length && int.TryParse(a.Numbers[i], out var av) ? av : 0;
            var bn = i < b.Numbers.Length && int.TryParse(b.Numbers[i], out var bv) ? bv : 0;
            if (an != bn) return an.CompareTo(bn);
        }
        var aPre = a.PreRelease.Length > 0;
        var bPre = b.PreRelease.Length > 0;
        if (aPre != bPre) return aPre ? -1 : 1;
        return string.Compare(a.PreRelease, b.PreRelease, StringComparison.OrdinalIgnoreCase);
    }

    public static bool VersionSatisfies(string version, string constraint, bool bareIsExact = true)
    {
        constraint = (constraint ?? "").Trim();
        if (constraint.Length == 0 || constraint == "*") return true;
        if (constraint.StartsWith("[") || constraint.StartsWith("("))
        {
            if (constraint.EndsWith("]") || constraint.EndsWith(")"))
            {
                var inside = constraint[1..^1];
                var comma = inside.IndexOf(',');
                if (comma < 0)
                    return constraint[0] == '[' && CompareVersions(version, inside.Trim()) == 0;
                var lower = inside[..comma].Trim();
                var upper = inside[(comma + 1)..].Trim();
                if (lower.Length > 0)
                {
                    var c = CompareVersions(version, lower);
                    if (c < 0 || (c == 0 && constraint[0] == '(')) return false;
                }
                if (upper.Length > 0)
                {
                    var c = CompareVersions(version, upper);
                    if (c > 0 || (c == 0 && constraint[^1] == ')')) return false;
                }
                return true;
            }
        }
        if (constraint.StartsWith(">=", StringComparison.Ordinal)) return CompareVersions(version, constraint[2..].Trim()) >= 0;
        if (constraint.StartsWith("<=", StringComparison.Ordinal)) return CompareVersions(version, constraint[2..].Trim()) <= 0;
        if (constraint.StartsWith(">", StringComparison.Ordinal)) return CompareVersions(version, constraint[1..].Trim()) > 0;
        if (constraint.StartsWith("<", StringComparison.Ordinal)) return CompareVersions(version, constraint[1..].Trim()) < 0;
        if (constraint.StartsWith("=", StringComparison.Ordinal)) return CompareVersions(version, constraint[1..].Trim()) == 0;
        if (bareIsExact) return CompareVersions(version, constraint) == 0;
        return CompareVersions(version, constraint) >= 0;
    }

    private static bool TryGetExactVersion(string constraint, out string version)
    {
        constraint = constraint.Trim();
        if (constraint.StartsWith("[") && constraint.EndsWith("]") && !constraint.Contains(','))
        {
            version = constraint[1..^1].Trim();
            return version.Length > 0;
        }
        version = constraint;
        return Regex.IsMatch(constraint, @"^\d+\.\d+\.\d+(?:[-+][0-9A-Za-z.-]+)?$");
    }

    private static List<string> ListVersions(string source, string id)
    {
        var versions = new List<string>();
        if (Directory.Exists(source))
        {
            foreach (var idDirectory in Directory.EnumerateDirectories(source))
            {
                if (!Path.GetFileName(idDirectory).Equals(id, StringComparison.OrdinalIgnoreCase)) continue;
                foreach (var versionDirectory in Directory.EnumerateDirectories(idDirectory))
                    versions.Add(Path.GetFileName(versionDirectory));
                break;
            }
            var prefix = id + ".";
            foreach (var file in Directory.EnumerateFiles(source, "*.nupkg"))
            {
                var name = Path.GetFileNameWithoutExtension(file);
                if (!name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                var version = name[prefix.Length..];
                if (version.Length > 0 && char.IsDigit(version[0])) versions.Add(version);
            }
            return versions.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }
        if (!source.StartsWith("http", StringComparison.OrdinalIgnoreCase)) return versions;
        try
        {
            using var http = CreateHttpClient();
            var baseUrl = source.EndsWith("/", StringComparison.Ordinal) ? source : source + "/";
            var url = baseUrl + id.ToLowerInvariant() + "/index.json";
            var json = http.GetStringAsync(url).GetAwaiter().GetResult();
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.TryGetProperty("versions", out var versionsElement) && versionsElement.ValueKind == JsonValueKind.Array)
                return versionsElement.EnumerateArray().Select(v => v.GetString() ?? "").Where(v => v.Length > 0).ToList();
        }
        catch
        {
            // Source is unreachable; try the next source or cache.
        }
        return versions;
    }

    private static string GlobalPackagesRoot()
    {
        var configured = Environment.GetEnvironmentVariable("NUGET_PACKAGES");
        if (!string.IsNullOrWhiteSpace(configured)) return configured!;
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (string.IsNullOrWhiteSpace(home))
            home = Environment.GetEnvironmentVariable("HOME") ?? Environment.GetEnvironmentVariable("USERPROFILE") ?? "";
        return Path.Combine(home, ".nuget", "packages");
    }

    private static List<string> ListCachedVersions(string id)
    {
        var versions = new List<string>();
        var root = GlobalPackagesRoot();
        if (!Directory.Exists(root)) return versions;
        var idDirectory = FindChildDirectory(root, id);
        if (idDirectory is null) return versions;
        foreach (var versionDirectory in Directory.EnumerateDirectories(idDirectory))
            versions.Add(Path.GetFileName(versionDirectory));
        return versions;
    }

    private static string? FindChildDirectory(string parent, string name)
    {
        if (!Directory.Exists(parent)) return null;
        foreach (var directory in Directory.EnumerateDirectories(parent))
        {
            if (Path.GetFileName(directory).Equals(name, StringComparison.OrdinalIgnoreCase)) return directory;
        }
        return null;
    }

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(45) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Veyra/1.0");
        return client;
    }

    private static bool TryInstallFromSource(
        string projectDirectory,
        string source,
        string id,
        string version,
        string targetFramework,
        out PackageLockEntry entry)
    {
        entry = new PackageLockEntry { Version = version };
        var targetDirectory = PackageDirectory(projectDirectory, id, version);

        if (Directory.Exists(source))
        {
            var idDirectory = FindChildDirectory(source, id);
            var looseDirectory = idDirectory is not null ? FindChildDirectory(idDirectory, version) : null;
            if (looseDirectory is not null)
            {
                if (Directory.Exists(targetDirectory)) Directory.Delete(targetDirectory, true);
                CopyDirectory(looseDirectory, targetDirectory);
                entry.Assemblies = SelectPackageAssemblies(targetDirectory, targetFramework, SdkBuild.CurrentHostRuntime())
                    .Select(f => Path.GetRelativePath(projectDirectory, f).Replace('\\', '/')).ToList();
                entry.NativeAssets = CollectNativeAssetsRelative(projectDirectory, targetDirectory);
                return entry.Assemblies.Count > 0 || FindNuspec(targetDirectory) is not null;
            }
            var nupkgPath = FindLocalNupkg(source, id, version);
            if (nupkgPath is not null)
                return InstallFromNupkg(projectDirectory, File.ReadAllBytes(nupkgPath), id, version, targetDirectory, targetFramework, entry);
            return false;
        }

        if (!source.StartsWith("http", StringComparison.OrdinalIgnoreCase)) return false;
        try
        {
            using var http = CreateHttpClient();
            var baseUrl = source.EndsWith("/", StringComparison.Ordinal) ? source : source + "/";
            var lower = id.ToLowerInvariant();
            var url = baseUrl + lower + "/" + version.ToLowerInvariant() + "/" + lower + "." + version.ToLowerInvariant() + ".nupkg";
            var bytes = http.GetByteArrayAsync(url).GetAwaiter().GetResult();
            return InstallFromNupkg(projectDirectory, bytes, id, version, targetDirectory, targetFramework, entry);
        }
        catch
        {
            return false;
        }
    }

    private static string? FindLocalNupkg(string source, string id, string version)
    {
        var expected = id + "." + version;
        foreach (var file in Directory.EnumerateFiles(source, "*.nupkg"))
        {
            var name = Path.GetFileNameWithoutExtension(file);
            if (name.Equals(expected, StringComparison.OrdinalIgnoreCase)) return file;
        }
        return null;
    }

    private static bool TryInstallFromCache(
        string projectDirectory,
        string id,
        string version,
        string targetFramework,
        out PackageLockEntry entry)
    {
        entry = new PackageLockEntry { Version = version };
        var root = GlobalPackagesRoot();
        if (!Directory.Exists(root)) return false;
        var idDirectory = FindChildDirectory(root, id);
        var versionDirectory = idDirectory is not null ? FindChildDirectory(idDirectory, version) : null;
        if (versionDirectory is null) return false;

        var targetDirectory = PackageDirectory(projectDirectory, id, version);
        if (Directory.Exists(targetDirectory)) Directory.Delete(targetDirectory, true);
        var nupkg = FindLocalNupkg(versionDirectory, id, version);
        if (nupkg is not null)
            return InstallFromNupkg(projectDirectory, File.ReadAllBytes(nupkg), id, version, targetDirectory, targetFramework, entry);

        CopyDirectory(versionDirectory, targetDirectory);
        entry.Assemblies = SelectPackageAssemblies(targetDirectory, targetFramework, SdkBuild.CurrentHostRuntime())
            .Select(f => Path.GetRelativePath(projectDirectory, f).Replace('\\', '/')).ToList();
        entry.NativeAssets = CollectNativeAssetsRelative(projectDirectory, targetDirectory);
        return entry.Assemblies.Count > 0 || FindNuspec(targetDirectory) is not null;
    }

    private static bool InstallFromNupkg(
        string projectDirectory,
        byte[] packageBytes,
        string id,
        string version,
        string targetDirectory,
        string targetFramework,
        PackageLockEntry entry)
    {
        if (Directory.Exists(targetDirectory)) Directory.Delete(targetDirectory, recursive: true);
        Directory.CreateDirectory(targetDirectory);
        using (var stream = new MemoryStream(packageBytes))
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Read))
        {
            foreach (var zipEntry in archive.Entries)
            {
                var normalized = zipEntry.FullName.Replace('\\', '/');
                if (normalized.EndsWith("/", StringComparison.Ordinal)) continue;
                if (normalized.Contains("..")) continue;
                var destination = Path.Combine(targetDirectory, normalized.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                zipEntry.ExtractToFile(destination, overwrite: true);
            }
        }
        entry.Version = version;
        entry.Sha256 = Convert.ToHexString(SHA256.HashData(packageBytes)).ToLowerInvariant();
        entry.Assemblies = SelectPackageAssemblies(targetDirectory, targetFramework, SdkBuild.CurrentHostRuntime())
            .Select(f => Path.GetRelativePath(projectDirectory, f).Replace('\\', '/')).ToList();
        entry.NativeAssets = CollectNativeAssetsRelative(projectDirectory, targetDirectory);
        return entry.Assemblies.Count > 0 || FindNuspec(targetDirectory) is not null;
    }

    private static string? FindNuspec(string packageDirectory)
    {
        if (!Directory.Exists(packageDirectory)) return null;
        return Directory.EnumerateFiles(packageDirectory, "*.nuspec", SearchOption.TopDirectoryOnly).FirstOrDefault()
            ?? Directory.EnumerateFiles(packageDirectory, "*.nuspec", SearchOption.AllDirectories).FirstOrDefault();
    }

    private static List<PackageDependency> ReadPackageDependencies(string packageDirectory, string targetFramework)
    {
        var result = new List<PackageDependency>();
        var nuspecPath = FindNuspec(packageDirectory);
        if (nuspecPath is null) return result;
        try
        {
            var document = XDocument.Load(nuspecPath);
            var metadata = document.Root?.Elements().FirstOrDefault(e => e.Name.LocalName == "metadata");
            var dependencies = metadata?.Elements().FirstOrDefault(e => e.Name.LocalName == "dependencies");
            if (dependencies is null) return result;

            IEnumerable<XElement> dependencyNodes;
            var groups = dependencies.Elements().Where(e => e.Name.LocalName == "group").ToList();
            if (groups.Count > 0)
            {
                var compatibleGroups = groups
                    .Select(g => (Group: g, Tfm: (string?)g.Attribute("targetFramework")?.Value))
                    .Where(x => string.IsNullOrWhiteSpace(x.Tfm) || IsTfmCompatible(x.Tfm!, targetFramework))
                    .ToList();
                var selected = compatibleGroups
                    .Where(x => !string.IsNullOrWhiteSpace(x.Tfm))
                    .OrderByDescending(x => TfmRank(x.Tfm!, targetFramework))
                    .Select(x => x.Group)
                    .FirstOrDefault();
                selected ??= compatibleGroups.FirstOrDefault(x => string.IsNullOrWhiteSpace(x.Tfm)).Group;
                if (selected is null) return result;
                dependencyNodes = selected.Elements().Where(e => e.Name.LocalName == "dependency");
            }
            else
            {
                dependencyNodes = dependencies.Elements().Where(e => e.Name.LocalName == "dependency");
            }
            foreach (var node in dependencyNodes)
            {
                var id = node.Attribute("id")?.Value?.Trim();
                if (string.IsNullOrWhiteSpace(id)) continue;
                var version = node.Attribute("version")?.Value?.Trim();
                if (string.IsNullOrWhiteSpace(version)) version = "0.0.0";
                result.Add(new PackageDependency(id!, version!));
            }
        }
        catch
        {
            // A missing or malformed nuspec means no transitive dependency metadata is available.
        }
        return result;
    }

    private static List<string> SelectPackageAssemblies(string packageDirectory, string targetFramework, string runtimeIdentifier)
    {
        var selected = new List<string>();
        var selectedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddFiles(IEnumerable<string> files, bool replace)
        {
            foreach (var file in files.OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
            {
                var name = Path.GetFileName(file);
                if (replace && selectedNames.Contains(name))
                {
                    selected.RemoveAll(f => Path.GetFileName(f).Equals(name, StringComparison.OrdinalIgnoreCase));
                    selectedNames.Remove(name);
                }
                if (!selectedNames.Add(name)) continue;
                selected.Add(file);
            }
        }

        var libDirectory = Path.Combine(packageDirectory, "lib");
        var refDirectory = Path.Combine(packageDirectory, "ref");
        var refTfm = ChooseBestTfm(refDirectory, targetFramework);
        var refFiles = refTfm is not null ? EnumerateDlls(Path.Combine(refDirectory, refTfm)).ToList() : new List<string>();
        if (refFiles.Count > 0)
        {
            AddFiles(refFiles, replace: false);
        }
        else
        {
            var libTfm = ChooseBestTfm(libDirectory, targetFramework);
            if (libTfm is not null)
                AddFiles(EnumerateDlls(Path.Combine(libDirectory, libTfm)), replace: false);
        }

        // Runtime-specific managed assets override the neutral implementation when present.
        var runtimesDirectory = Path.Combine(packageDirectory, "runtimes");
        if (Directory.Exists(runtimesDirectory))
        {
            var ridDirectory = FindChildDirectory(runtimesDirectory, runtimeIdentifier);
            if (ridDirectory is not null)
            {
                var ridLib = Path.Combine(ridDirectory, "lib");
                var ridTfm = ChooseBestTfm(ridLib, targetFramework);
                if (ridTfm is not null)
                    AddFiles(EnumerateDlls(Path.Combine(ridLib, ridTfm)), replace: true);
            }
        }

        if (selected.Count == 0)
        {
            // Fallback for loose test packages and packages with non-standard layouts.
            var rootDlls = Directory.Exists(packageDirectory)
                ? Directory.EnumerateFiles(packageDirectory, "*.dll", SearchOption.TopDirectoryOnly)
                : Enumerable.Empty<string>();
            AddFiles(rootDlls, replace: false);
        }
        if (selected.Count == 0 && Directory.Exists(packageDirectory))
        {
            var excluded = new[] { "runtimes", "build", "buildTransitive", "buildMultiTargeting", "content", "contentFiles", "tools", "_rels", "package" };
            var fallback = Directory.EnumerateFiles(packageDirectory, "*.dll", SearchOption.AllDirectories)
                .Where(f => !Path.GetRelativePath(packageDirectory, f)
                    .Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                    .Any(part => excluded.Contains(part, StringComparer.OrdinalIgnoreCase)));
            AddFiles(fallback, replace: false);
        }
        return selected;
    }

    private static IEnumerable<string> EnumerateDlls(string directory)
        => Directory.Exists(directory) ? Directory.EnumerateFiles(directory, "*.dll", SearchOption.TopDirectoryOnly) : Enumerable.Empty<string>();

    private static string? ChooseBestTfm(string baseDirectory, string targetFramework)
    {
        if (!Directory.Exists(baseDirectory)) return null;
        var candidates = Directory.EnumerateDirectories(baseDirectory).Select(Path.GetFileName).Where(n => !string.IsNullOrEmpty(n)).Cast<string>().ToList();
        string? best = null;
        var bestRank = -1;
        foreach (var candidate in candidates)
        {
            var rank = TfmRank(candidate, targetFramework);
            if (rank < 0) continue;
            if (rank > bestRank || (rank == bestRank && best is not null && CompareVersions(NormalizeTfm(candidate), NormalizeTfm(best)) > 0))
            {
                best = candidate;
                bestRank = rank;
            }
        }
        return best;
    }

    private static string NormalizeTfm(string tfm)
    {
        var value = tfm.Trim().ToLowerInvariant();
        if (value.StartsWith(".")) value = value[1..];
        var dash = value.IndexOf('-');
        if (dash > 0) value = value[..dash];
        return value;
    }

    private static (string Family, int Major, int Minor)? ParseTfm(string tfm)
    {
        var normalized = NormalizeTfm(tfm);
        string family;
        string versionPart;
        if (normalized.StartsWith("netstandard", StringComparison.Ordinal))
        {
            family = "netstandard";
            versionPart = normalized["netstandard".Length..];
        }
        else if (normalized.StartsWith("netcoreapp", StringComparison.Ordinal))
        {
            family = "netcoreapp";
            versionPart = normalized["netcoreapp".Length..];
        }
        else if (normalized.StartsWith("net", StringComparison.Ordinal))
        {
            family = "net";
            versionPart = normalized["net".Length..];
        }
        else
        {
            return null;
        }
        var parts = versionPart.Split('.');
        if (parts.Length == 0 || !int.TryParse(parts[0], out var major)) return null;
        var minor = parts.Length > 1 && int.TryParse(parts[1], out var parsedMinor) ? parsedMinor : 0;
        if (family == "net" && major < 5 && versionPart.Length > 2) return null;
        return (family, major, minor);
    }

    private static bool IsTfmCompatible(string candidateTfm, string targetFramework)
    {
        return TfmRank(candidateTfm, targetFramework) >= 0;
    }

    private static int TfmRank(string candidateTfm, string targetFramework)
    {
        var candidate = ParseTfm(candidateTfm);
        var target = ParseTfm(targetFramework);
        if (candidate is null || target is null) return -1;
        var c = candidate.Value;
        var t = target.Value;
        if (t.Family == "netstandard")
        {
            if (c.Family != "netstandard" || c.Major > t.Major || (c.Major == t.Major && c.Minor > t.Minor)) return -1;
            return c.Major * 100 + c.Minor;
        }
        if (t.Family != "net") return -1;
        if (c.Family == "net")
        {
            if (c.Major > t.Major || (c.Major == t.Major && c.Minor > t.Minor)) return -1;
            return 10000 + c.Major * 100 + c.Minor;
        }
        if (c.Family == "netstandard")
        {
            if (c.Major > 2 || (c.Major == 2 && c.Minor > 1)) return -1;
            return 1000 + c.Major * 100 + c.Minor;
        }
        return -1;
    }

    private static void CopyDirectory(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(source, file);
            var target = Path.Combine(destination, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, overwrite: true);
        }
    }

    /// <summary>Collects native runtime assets stored under <c>runtimes/&lt;rid&gt;/native/</c>.</summary>
    private static List<string> CollectNativeAssetsRelative(string projectDirectory, string packageDirectory)
    {
        var runtimes = Path.Combine(packageDirectory, "runtimes");
        if (!Directory.Exists(runtimes)) return new List<string>();
        return Directory.EnumerateFiles(runtimes, "*", SearchOption.AllDirectories)
            .Where(f =>
            {
                var parts = Path.GetRelativePath(runtimes, f).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                return parts.Length >= 3 && parts[1].Equals("native", StringComparison.OrdinalIgnoreCase);
            })
            .Select(f => Path.GetRelativePath(projectDirectory, f).Replace('\\', '/'))
            .ToList();
    }

    /// <summary>
    /// Returns package native assets that match the target runtime identifier (host runtime when null).
    /// For example Raylib-cs supplies <c>runtimes/linux-x64/native/libraylib.so</c>.
    /// </summary>
    public static List<string> CollectNativeAssets(string projectDirectory, string? runtimeIdentifier = null)
    {
        var result = new List<string>();
        var lockFile = LoadLock(projectDirectory);
        if (lockFile is null) return result;
        var rid = string.IsNullOrWhiteSpace(runtimeIdentifier) ? SdkBuild.CurrentHostRuntime() : runtimeIdentifier!;
        foreach (var package in lockFile.Packages)
        {
            var packageDirectory = Path.Combine(projectDirectory, PackagesDirectoryName, package.Key.ToLowerInvariant(), package.Value.Version);
            var candidates = package.Value.NativeAssets.Count > 0
                ? package.Value.NativeAssets.Select(a => Path.Combine(projectDirectory, a.Replace('/', Path.DirectorySeparatorChar))).ToList()
                : CollectNativeAssetsRelative(projectDirectory, packageDirectory).Select(a => Path.Combine(projectDirectory, a.Replace('/', Path.DirectorySeparatorChar))).ToList();
            foreach (var candidate in candidates)
            {
                if (!File.Exists(candidate)) continue;
                var parts = Path.GetRelativePath(packageDirectory, candidate).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (parts.Length < 4 || !parts[0].Equals("runtimes", StringComparison.OrdinalIgnoreCase)) continue;
                if (!parts[1].Equals(rid, StringComparison.OrdinalIgnoreCase)) continue;
                if (!parts[2].Equals("native", StringComparison.OrdinalIgnoreCase)) continue;
                if (!result.Contains(candidate, StringComparer.Ordinal)) result.Add(candidate);
            }
        }
        return result;
    }

    private static List<string> CollectAssemblies(string projectDirectory, PackageLock lockFile, DiagnosticBag diagnostics)
    {
        var references = new List<string>();
        foreach (var package in lockFile.Packages)
        {
            foreach (var relative in package.Value.Assemblies)
            {
                var full = Path.Combine(projectDirectory, relative.Replace('/', Path.DirectorySeparatorChar));
                if (File.Exists(full))
                {
                    if (!references.Contains(full)) references.Add(full);
                }
                else
                {
                    diagnostics.Error("VEY5403", $"Restored file for package '{package.Key}' is missing: {relative}. Run 'veyra restore'.", SourceSpan.Synthetic());
                }
            }
        }
        return references;
    }
}
