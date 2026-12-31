using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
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
    public Dictionary<string, PackageLockEntry> Packages { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>
/// NuGet-compatible package management for Veyra projects. Packages are restored from
/// veyra.toml sources (local directories or the NuGet v3 flat-container API), pinned in
/// veyra.lock.json and referenced as .NET assemblies during compilation.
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
    };

    public static PackageLock? LoadLock(string projectDirectory)
    {
        var path = Path.Combine(projectDirectory, LockFileName);
        if (!File.Exists(path)) return null;
        try
        {
            return JsonSerializer.Deserialize<PackageLock>(File.ReadAllText(path), JsonOptions);
        }
        catch
        {
            return null;
        }
    }

    public static void SaveLock(string projectDirectory, PackageLock lockFile)
    {
        File.WriteAllText(Path.Combine(projectDirectory, LockFileName), JsonSerializer.Serialize(lockFile, JsonOptions) + "\n");
    }

    public static List<string> RestoreIfNeeded(string projectDirectory, Veyra.Core.Configuration.VeyraManifest manifest, DiagnosticBag diagnostics, bool force = false)
    {
        var lockFile = LoadLock(projectDirectory);
        var needsRestore = force || lockFile is null;
        if (!needsRestore)
        {
            foreach (var dependency in manifest.Dependencies)
            {
                if (!lockFile!.Packages.TryGetValue(dependency.Key, out var entry))
                {
                    needsRestore = true;
                    break;
                }
                if (dependency.Value != "*" && !entry.Version.Equals(dependency.Value, StringComparison.OrdinalIgnoreCase))
                {
                    needsRestore = true;
                    break;
                }
                foreach (var assembly in entry.Assemblies)
                {
                    if (!File.Exists(Path.Combine(projectDirectory, assembly.Replace('/', Path.DirectorySeparatorChar))))
                    {
                        needsRestore = true;
                        break;
                    }
                }
                foreach (var asset in entry.NativeAssets)
                {
                    if (!File.Exists(Path.Combine(projectDirectory, asset.Replace('/', Path.DirectorySeparatorChar))))
                    {
                        needsRestore = true;
                        break;
                    }
                }
                if (needsRestore) break;
            }
        }
        if (needsRestore) return Restore(projectDirectory, manifest, diagnostics, update: force);
        return CollectAssemblies(projectDirectory, lockFile!, diagnostics);
    }

    public static List<string> Restore(string projectDirectory, Veyra.Core.Configuration.VeyraManifest manifest, DiagnosticBag diagnostics, bool update = false)
    {
        var previous = LoadLock(projectDirectory);
        var result = new PackageLock();
        foreach (var dependency in manifest.Dependencies)
        {
            var name = dependency.Key;
            var requested = dependency.Value;
            try
            {
                if (!update && previous is not null && previous.Packages.TryGetValue(name, out var previousEntry) && previousEntry.Assemblies.Count > 0 &&
                    (requested == "*" || requested == previousEntry.Version) &&
                    previousEntry.Assemblies.All(a => File.Exists(Path.Combine(projectDirectory, a.Replace('/', Path.DirectorySeparatorChar)))) &&
                    previousEntry.NativeAssets.All(a => File.Exists(Path.Combine(projectDirectory, a.Replace('/', Path.DirectorySeparatorChar)))))
                {
                    result.Packages[name] = previousEntry;
                    continue;
                }
                var installed = ResolveAndInstall(projectDirectory, manifest, name, requested, update, previous, diagnostics);
                if (installed is null) continue;
                result.Packages[name] = installed;
            }
            catch (Exception ex)
            {
                diagnostics.Error("VEY5401", $"Failed to restore package '{name}': {ex.Message}", SourceSpan.Synthetic());
            }
        }
        if (!diagnostics.HasErrors) SaveLock(projectDirectory, result);
        return CollectAssemblies(projectDirectory, result, diagnostics);
    }

    private static PackageLockEntry? ResolveAndInstall(string projectDirectory, Veyra.Core.Configuration.VeyraManifest manifest, string id, string requested,
        bool update, PackageLock? previous, DiagnosticBag diagnostics)
    {
        var sources = manifest.PackageSources.Count > 0
            ? manifest.PackageSources.Select(p => ResolveSourcePath(projectDirectory, p.Value)).ToList()
            : new List<string> { NuGetFlatContainer };

        // Reuse the pinned version on normal restores when it is still compatible.
        if (!update && requested == "*" && previous is not null && previous.Packages.TryGetValue(id, out var pinned))
            requested = pinned.Version;

        if (requested != "*")
        {
            foreach (var source in sources)
            {
                if (TryInstallFromSource(projectDirectory, source, id, requested, out var entry)) return entry;
            }
        }
        else
        {
            foreach (var source in sources)
            {
                var versions = ListVersions(source, id);
                foreach (var version in versions.OrderByDescending(v => v, Comparer<string>.Create(CompareVersions)))
                {
                    if (TryInstallFromSource(projectDirectory, source, id, version, out var entry)) return entry;
                }
            }
        }
        var location = string.Join(", ", sources);
        diagnostics.Error("VEY5402", $"Package '{id}'{(requested == "*" ? "" : " " + requested)} was not found in the configured package sources: {location}.", SourceSpan.Synthetic());
        return null;
    }

    private static string ResolveSourcePath(string projectDirectory, string source)
    {
        if (source.StartsWith("http", StringComparison.OrdinalIgnoreCase) || Path.IsPathRooted(source)) return source;
        return Path.GetFullPath(Path.Combine(projectDirectory, source));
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

    private static List<string> ListVersions(string source, string id)
    {
        if (Directory.Exists(source))
        {
            var versions = new List<string>();
            var direct = Path.Combine(source, id);
            if (Directory.Exists(direct)) versions.AddRange(Directory.EnumerateDirectories(direct).Select(d => Path.GetFileName(d)));
            foreach (var file in Directory.EnumerateFiles(source, id + ".*.nupkg"))
            {
                var name = Path.GetFileNameWithoutExtension(file);
                versions.Add(name[(id.Length + 1)..]);
            }
            return versions.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }
        if (!source.StartsWith("http", StringComparison.OrdinalIgnoreCase)) return new List<string>();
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
            // Source is unreachable; try the next source.
        }
        return new List<string>();
    }

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(45) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Veyra/1.0");
        return client;
    }

    private static bool TryInstallFromSource(string projectDirectory, string source, string id, string version, out PackageLockEntry entry)
    {
        entry = new PackageLockEntry { Version = version };
        var targetDirectory = Path.Combine(projectDirectory, PackagesDirectoryName, id.ToLowerInvariant(), version);

        if (Directory.Exists(source))
        {
            // Local directory source: either <source>/<id>/<version>/ (loose files) or <source>/<id>.<version>.nupkg.
            var looseDirectory = Path.Combine(source, id, version);
            if (Directory.Exists(looseDirectory))
            {
                if (Directory.Exists(targetDirectory)) Directory.Delete(targetDirectory, recursive: true);
                CopyDirectory(looseDirectory, targetDirectory);
                entry.Assemblies = CollectDllsRelative(projectDirectory, targetDirectory);
                entry.NativeAssets = CollectNativeAssetsRelative(projectDirectory, targetDirectory);
                return entry.Assemblies.Count > 0;
            }
            var nupkgPath = Path.Combine(source, id + "." + version + ".nupkg");
            if (!File.Exists(nupkgPath))
            {
                var alt = Path.Combine(source, id.ToLowerInvariant() + "." + version + ".nupkg");
                if (File.Exists(alt)) nupkgPath = alt;
            }
            if (File.Exists(nupkgPath))
            {
                return InstallFromNupkg(projectDirectory, File.ReadAllBytes(nupkgPath), id, version, targetDirectory, entry);
            }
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
            return InstallFromNupkg(projectDirectory, bytes, id, version, targetDirectory, entry);
        }
        catch
        {
            return false;
        }
    }

    private static bool InstallFromNupkg(string projectDirectory, byte[] packageBytes, string id, string version, string targetDirectory, PackageLockEntry entry)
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
        var dlls = SelectLibAssemblies(targetDirectory);
        entry.Sha256 = Convert.ToHexString(SHA256.HashData(packageBytes)).ToLowerInvariant();
        entry.Assemblies = dlls.Select(d => Path.GetRelativePath(projectDirectory, d).Replace('\\', '/')).ToList();
        entry.NativeAssets = CollectNativeAssetsRelative(projectDirectory, targetDirectory);
        return entry.Assemblies.Count > 0;
    }

    private static List<string> SelectLibAssemblies(string packageDirectory)
    {
        var libDirectory = Path.Combine(packageDirectory, "lib");
        if (!Directory.Exists(libDirectory))
        {
            return Directory.EnumerateFiles(packageDirectory, "*.dll", SearchOption.AllDirectories)
                .Where(f => !Path.GetFileName(f).Equals("_._", StringComparison.Ordinal))
                .ToList();
        }
        string[] priority = { "net10.0", "net9.0", "net8.0", "net7.0", "net6.0", "netstandard2.1", "netstandard2.0" };
        foreach (var tfm in priority)
        {
            var directory = Path.Combine(libDirectory, tfm);
            if (!Directory.Exists(directory)) continue;
            var dlls = Directory.EnumerateFiles(directory, "*.dll", SearchOption.TopDirectoryOnly).ToList();
            if (dlls.Count > 0) return dlls;
        }
        foreach (var directory in Directory.EnumerateDirectories(libDirectory).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
        {
            var dlls = Directory.EnumerateFiles(directory, "*.dll", SearchOption.TopDirectoryOnly).ToList();
            if (dlls.Count > 0) return dlls;
        }
        return Directory.EnumerateFiles(libDirectory, "*.dll", SearchOption.AllDirectories).ToList();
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

    private static List<string> CollectDllsRelative(string projectDirectory, string directory)
    {
        if (!Directory.Exists(directory)) return new List<string>();
        var runtimeRoot = Path.Combine(directory, "runtimes") + Path.DirectorySeparatorChar;
        return Directory.EnumerateFiles(directory, "*.dll", SearchOption.AllDirectories)
            .Where(f => !f.StartsWith(runtimeRoot, StringComparison.Ordinal))
            .Select(f => Path.GetRelativePath(projectDirectory, f).Replace('\\', '/'))
            .ToList();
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
