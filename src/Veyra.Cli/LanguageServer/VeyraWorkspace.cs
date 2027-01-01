using System.Security.Cryptography;
using System.Text;
using Veyra.Core;
using Veyra.Core.Configuration;
using Veyra.Core.Diagnostics;
using Veyra.Core.Syntax;
using Veyra.Cli;
using Veyra.Parsing;
using Veyra.Profiles;
using Veyra.Semantics;

namespace Veyra.LanguageServer;

public sealed class OpenDocument
{
    public string Path { get; }
    public string Uri { get; }
    public string Text { get; set; }
    public int Version { get; set; }
    public LineMap Map { get; set; }

    public OpenDocument(string path, string uri, string text, int version)
    {
        Path = path;
        Uri = uri;
        Text = text;
        Version = version;
        Map = new LineMap(text);
    }
}

public sealed class ParsedFile
{
    public string Path { get; init; } = "";
    public string Hash { get; init; } = "";
    public SourceText Source { get; init; } = null!;
    public ParseResult Result { get; init; } = null!;
}

public sealed class AnalysisSnapshot
{
    public IReadOnlyList<string> Files { get; init; } = Array.Empty<string>();
    public IReadOnlyDictionary<string, ParsedFile> Parsed { get; init; } = new Dictionary<string, ParsedFile>();
    public CompilationUnit Unit { get; init; } = null!;
    public SemanticModel? Model { get; init; }
    public IReadOnlyList<Diagnostic> Diagnostics { get; init; } = Array.Empty<Diagnostic>();
    public IReadOnlyList<string> DependencyReferences { get; init; } = Array.Empty<string>();
    public string DependencyFingerprint { get; init; } = "";
    public LanguageProfile Profile { get; init; } = null!;
    public string? ProjectDirectory { get; init; }
    public VeyraManifest? Manifest { get; init; }
    public string Key { get; init; } = "";
    public IReadOnlySet<string> DeclaredNamespaces { get; init; } = new HashSet<string>();
    public IReadOnlySet<string> ImportedNamespaces { get; init; } = new HashSet<string>();
    public bool UsesStd { get; init; }
    /// <summary>Manifest and dependency diagnostics that are not attached to a source file.</summary>
    public IReadOnlyList<Diagnostic> ConfigurationDiagnostics { get; init; } = Array.Empty<Diagnostic>();

    public IEnumerable<Diagnostic> DiagnosticsFor(string path) =>
        Diagnostics.Where(d => PathsEqual(d.Span.FilePath, path));

    public static bool PathsEqual(string? a, string? b)
    {
        if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b)) return false;
        var na = Normalize(a!);
        var nb = Normalize(b!);
        return string.Equals(na, nb, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    }

    public static string Normalize(string path)
    {
        try
        {
            return System.IO.Path.GetFullPath(path);
        }
        catch
        {
            return path;
        }
    }
}

/// <summary>Owns open editor buffers, project discovery, parse caching and semantic analysis.</summary>
public sealed class VeyraWorkspace
{
    private readonly object _gate = new();
    private readonly Dictionary<string, OpenDocument> _open = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ParsedFile> _parseCache = new(StringComparer.Ordinal);
    private readonly Dictionary<string, AnalysisSnapshot> _snapshots = new(StringComparer.Ordinal);
    private readonly TextWriter _log;
    private string? _activePath;
    private string? _workspaceRoot;
    private string? _lastDependencyLogKey;

    public VeyraWorkspace(TextWriter? log = null)
    {
        _log = log ?? TextWriter.Null;
    }

    public IReadOnlyList<OpenDocument> OpenDocuments
    {
        get { lock (_gate) return _open.Values.ToList(); }
    }

    public string? ActivePath
    {
        get { lock (_gate) return _activePath; }
    }

    public string? WorkspaceRoot
    {
        get { lock (_gate) return _workspaceRoot; }
    }

    public void Open(string uri, string path, string text, int version)
    {
        lock (_gate)
        {
            var doc = new OpenDocument(path, uri, text, version);
            _open[path] = doc;
            _activePath = path;
        }
    }

    public OpenDocument? Change(string uri, string path, IReadOnlyList<JsonContentChange> changes, int version)
    {
        lock (_gate)
        {
            if (!_open.TryGetValue(path, out var doc)) return null;
            foreach (var change in changes)
            {
                if (change.Range is null) doc.Text = change.Text;
                else
                {
                    var (text, map) = doc.Map.Apply(change.Range, change.Text);
                    doc.Text = text;
                    doc.Map = map;
                }
            }
            doc.Map = new LineMap(doc.Text);
            doc.Version = version;
            _activePath = path;
            return doc;
        }
    }

    public OpenDocument? Save(string path, string? text)
    {
        lock (_gate)
        {
            if (!_open.TryGetValue(path, out var doc)) return null;
            if (text is not null)
            {
                doc.Text = text;
                doc.Map = new LineMap(text);
            }
            return doc;
        }
    }

    public void Close(string path)
    {
        lock (_gate)
        {
            _open.Remove(path);
            if (_activePath == path) _activePath = _open.Keys.FirstOrDefault();
        }
    }

    public void Invalidate()
    {
        lock (_gate)
        {
            _snapshots.Clear();
        }
    }

    /// <summary>Sets the workspace root reported by the LSP initialize request.</summary>
    public void SetWorkspaceRoot(string? rootPath)
    {
        lock (_gate)
        {
            if (string.IsNullOrWhiteSpace(rootPath))
            {
                _workspaceRoot = null;
                return;
            }
            try
            {
                var full = Path.GetFullPath(rootPath!);
                _workspaceRoot = Directory.Exists(full) ? full : Path.GetDirectoryName(full) ?? full;
            }
            catch
            {
                _workspaceRoot = rootPath;
            }
        }
    }

    public string? FindProjectRoot(string? hintPath)
    {
        var start = hintPath;
        if (string.IsNullOrEmpty(start))
        {
            lock (_gate) start = _workspaceRoot ?? _activePath ?? _open.Keys.FirstOrDefault();
        }
        if (string.IsNullOrEmpty(start)) return null;
        var directory = Directory.Exists(start) ? start : Path.GetDirectoryName(start);
        if (string.IsNullOrEmpty(directory)) return null;
        return FindProjectDirectory(directory!);
    }

    public static string? FindProjectDirectory(string startDirectory)
    {
        var directory = Path.GetFullPath(startDirectory);
        while (!string.IsNullOrEmpty(directory))
        {
            if (File.Exists(Path.Combine(directory, VeyraManifest.FileName))) return directory;
            var parent = Path.GetDirectoryName(directory);
            if (parent == directory) break;
            directory = parent;
        }
        return null;
    }

    public string? RuntimeAssemblyPath()
    {
        var local = Path.Combine(AppContext.BaseDirectory, "Veyra.Runtime.dll");
        if (File.Exists(local)) return local;
        var assemblyDir = Path.GetDirectoryName(typeof(VeyraWorkspace).Assembly.Location);
        if (!string.IsNullOrEmpty(assemblyDir))
        {
            var candidate = Path.Combine(assemblyDir!, "Veyra.Runtime.dll");
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    public AnalysisSnapshot GetSnapshot(string? hintPath = null)
    {
        lock (_gate)
        {
            var projectDirectory = FindProjectRoot(hintPath)
                ?? FindProjectRoot(_activePath)
                ?? FindProjectRoot(_workspaceRoot)
                ?? FindProjectRoot(_open.Keys.FirstOrDefault());
            VeyraManifest? manifest = null;
            var manifestBag = new DiagnosticBag();
            var dependencyReferences = new List<string>();
            var dependencyFingerprint = "";
            DependencyResolution? dependencyResolution = null;
            if (projectDirectory is not null)
            {
                var manifestPath = Path.Combine(projectDirectory, VeyraManifest.FileName);
                if (File.Exists(manifestPath)) manifest = VeyraManifest.Load(manifestPath, manifestBag);
                if (manifest is not null && manifest.Dependencies.Count > 0)
                {
                    try
                    {
                        var resolution = PackageManager.ResolveForProject(projectDirectory, manifest);
                        dependencyResolution = resolution;
                        dependencyReferences.AddRange(resolution.References);
                        dependencyFingerprint = resolution.Fingerprint;
                        manifestBag.AddRange(resolution.Diagnostics);
                    }
                    catch (Exception ex)
                    {
                        manifestBag.Error("VEY5401", $"Failed to resolve project dependencies: {ex.Message}", SourceSpan.Synthetic());
                        _log.WriteLine($"[veyra-lsp] dependency resolution failed for '{projectDirectory}': {ex.Message}");
                    }
                }
            }
            var manifestStamp = projectDirectory is null ? "" : GetManifestStamp(Path.Combine(projectDirectory, VeyraManifest.FileName));
            var dependencyLogKey = $"{projectDirectory ?? "<none>"}|{manifest?.TargetFramework ?? ""}|{manifest?.Dependencies.Count ?? -1}|{dependencyFingerprint}|{manifestStamp}";
            var logDependencyState = false;
            if (!string.Equals(_lastDependencyLogKey, dependencyLogKey, StringComparison.Ordinal))
            {
                _lastDependencyLogKey = dependencyLogKey;
                logDependencyState = true;
                LogProjectDependencyState(projectDirectory, manifest, dependencyResolution, dependencyReferences);
            }
            var profileName = manifest?.Profile ?? "Default";
            var registry = new ProfileRegistry(projectDirectory);
            var profile = registry.Resolve(profileName, new DiagnosticBag());
            if (profile is null)
            {
                profile = new ProfileRegistry().Resolve("Default", new DiagnosticBag())!;
            }

            var fileSet = new SortedSet<string>(StringComparer.Ordinal);
            if (projectDirectory is not null && manifest is not null)
            {
                var sourceDirectories = manifest.Sources.Count > 0 ? manifest.Sources : new List<string> { "." };
                foreach (var relative in sourceDirectories)
                {
                    var directory = Path.GetFullPath(Path.Combine(projectDirectory, relative));
                    if (!Directory.Exists(directory)) continue;
                    foreach (var file in Directory.EnumerateFiles(directory, "*.vey", SearchOption.AllDirectories))
                        fileSet.Add(Path.GetFullPath(file));
                }
            }
            foreach (var path in _open.Keys)
            {
                var fullPath = Path.GetFullPath(path);
                var openProject = FindProjectDirectory(Path.GetDirectoryName(fullPath) ?? fullPath);
                if (projectDirectory is null)
                {
                    if (openProject is null) fileSet.Add(fullPath);
                }
                else if (openProject is not null && AnalysisSnapshot.PathsEqual(openProject, projectDirectory))
                {
                    fileSet.Add(fullPath);
                }
            }

            var files = fileSet.ToList();
            if (projectDirectory is not null && manifest?.Entry is { Length: > 0 } entry)
            {
                var entryPath = Path.GetFullPath(Path.Combine(projectDirectory, entry));
                if (files.Remove(entryPath)) files.Insert(0, entryPath);
            }
            if (files.Count == 0)
            {
                var empty = new AnalysisSnapshot
                {
                    Unit = new CompilationUnit(SourceSpan.Synthetic(), ""),
                    Profile = profile,
                    ProjectDirectory = projectDirectory,
                    Manifest = manifest,
                    DependencyReferences = dependencyReferences,
                    DependencyFingerprint = dependencyFingerprint,
                    Key = "empty:" + profile.Name,
                    UsesStd = false,
                    ConfigurationDiagnostics = manifestBag.Items.ToList(),
                };
                return empty;
            }

            var texts = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var file in files)
            {
                if (_open.TryGetValue(file, out var open)) texts[file] = open.Text;
                else
                {
                    try
                    {
                        texts[file] = File.ReadAllText(file);
                    }
                    catch (IOException)
                    {
                        texts[file] = "";
                    }
                    catch (UnauthorizedAccessException)
                    {
                        texts[file] = "";
                    }
                }
            }

            var keyBuilder = new StringBuilder();
            keyBuilder.Append(profile.Name).Append('|').Append(projectDirectory ?? "").Append('|');
            keyBuilder.Append(dependencyFingerprint).Append('|');
            if (projectDirectory is not null)
            {
                var manifestPath = Path.Combine(projectDirectory, VeyraManifest.FileName);
                if (File.Exists(manifestPath)) keyBuilder.Append(File.GetLastWriteTimeUtc(manifestPath).Ticks).Append('|');
            }
            foreach (var file in files)
            {
                keyBuilder.Append(file).Append(':').Append(Hash(texts[file])).Append('|');
            }
            var key = keyBuilder.ToString();
            if (_snapshots.TryGetValue(key, out var cachedSnapshot)) return cachedSnapshot;

            var parsed = new Dictionary<string, ParsedFile>(StringComparer.Ordinal);
            foreach (var file in files)
            {
                var text = texts[file];
                var hash = Hash(text);
                if (_parseCache.TryGetValue(file, out var cached) && cached.Hash == hash && ReferenceEquals(cached.Result.Source.Text, text) || (cached is not null && cached.Hash == hash))
                {
                    parsed[file] = cached!;
                    continue;
                }
                ParseResult result;
                try
                {
                    result = ParserFactory.Parse(new SourceText(text, file), profile);
                }
                catch (Exception ex)
                {
                    _log.WriteLine($"[veyra-lsp] parse failed for {file}: {ex.Message}");
                    result = ParserFactory.Parse(new SourceText("", file), profile);
                }
                var parsedEntry = new ParsedFile { Path = file, Hash = hash, Source = result.Source, Result = result };
                parsed[file] = parsedEntry;
                _parseCache[file] = parsedEntry;
            }

            var combined = new CompilationUnit(SourceSpan.Synthetic(), projectDirectory ?? Path.GetDirectoryName(files[0]) ?? "");
            foreach (var file in files)
            {
                var unit = parsed[file].Result.Unit;
                combined.Imports.AddRange(unit.Imports);
                combined.Usings.AddRange(unit.Usings);
                combined.Declarations.AddRange(unit.Declarations);
            }
            foreach (var file in files)
            {
                combined.TopLevelStatements.AddRange(parsed[file].Result.Unit.TopLevelStatements);
            }

            var bag = new DiagnosticBag();
            foreach (var file in files) bag.AddRange(parsed[file].Result.Diagnostics);
            bag.AddRange(manifestBag.Items);
            SemanticModel? model = null;
            var runtimePath = RuntimeAssemblyPath();
            var baseDirectory = projectDirectory ?? Path.GetDirectoryName(files[0]) ?? Directory.GetCurrentDirectory();
            try
            {
                var options = new SemanticOptions
                {
                    ReferencePaths = dependencyReferences,
                    RuntimeAssemblyPath = runtimePath,
                    ScopeMappings = profile.ScopeMappings,
                    NativeIncludeDirectories = new[] { baseDirectory, Path.Combine(baseDirectory, "native"), Path.Combine(baseDirectory, "include") },
                    BaseDirectory = baseDirectory,
                };
                model = SemanticAnalyzer.Analyze(combined, bag, options);
            }
            catch (Exception ex)
            {
                _log.WriteLine($"[veyra-lsp] semantic analysis failed: {ex}");
            }

            if (logDependencyState)
            {
                if (model?.Metadata is { } metadata)
                {
                    _log.WriteLine($"[veyra-lsp] metadata references loaded: {metadata.LoadedReferencePaths.Count} (external: {metadata.LoadedExternalReferencePaths.Count})");
                    foreach (var reference in dependencyReferences)
                    {
                        var fileName = Path.GetFileName(reference);
                        var loaded = metadata.IsReferenceLoaded(reference);
                        _log.WriteLine($"[veyra-lsp] metadata assembly: {fileName} loaded={(loaded ? "yes" : "no")} -> {reference}");
                        if (loaded)
                        {
                            var assemblyNamespaces = metadata.GetNamespacesForReference(reference);
                            _log.WriteLine($"[veyra-lsp] metadata namespaces from {fileName}: {assemblyNamespaces.Count}" +
                                (assemblyNamespaces.Count == 0 ? "" : $" [{string.Join(", ", assemblyNamespaces)}]"));
                        }
                    }
                    var metadataNamespaces = metadata.GetAllNamespaces();
                    var raylibNamespace = metadataNamespaces.Contains("Raylib_cs", StringComparer.Ordinal);
                    var nonSystem = metadataNamespaces
                        .Where(n => !n.Equals("System", StringComparison.Ordinal) &&
                                    !n.StartsWith("System.", StringComparison.Ordinal) &&
                                    !n.StartsWith("FxResources", StringComparison.Ordinal))
                        .Take(40)
                        .ToList();
                    _log.WriteLine($"[veyra-lsp] metadata namespaces: {metadataNamespaces.Count}; Raylib_cs discovered: {(raylibNamespace ? "yes" : "no")}; non-System: {(nonSystem.Count == 0 ? "<none>" : string.Join(", ", nonSystem))}");
                }
                else
                {
                    _log.WriteLine("[veyra-lsp] metadata resolver: unavailable");
                }
            }

            var namespaces = new HashSet<string>(StringComparer.Ordinal);
            CollectNamespaces(combined.Declarations, namespaces);
            var imported = new HashSet<string>(StringComparer.Ordinal);
            foreach (var import in combined.Imports)
            {
                if (import.Kind == ImportKind.DotNetNamespace && namespaces.Contains(import.Target)) imported.Add(import.Target);
            }
            var usesStd = combined.Imports.Any(i => i.Kind == ImportKind.StandardLibrary);

            var snapshot = new AnalysisSnapshot
            {
                Files = files,
                Parsed = parsed,
                Unit = combined,
                Model = model,
                Diagnostics = bag.Items.ToList(),
                Profile = profile,
                ProjectDirectory = projectDirectory,
                Manifest = manifest,
                DependencyReferences = dependencyReferences,
                DependencyFingerprint = dependencyFingerprint,
                Key = key,
                DeclaredNamespaces = namespaces,
                ImportedNamespaces = imported,
                UsesStd = usesStd,
                ConfigurationDiagnostics = manifestBag.Items.ToList(),
            };
            if (_snapshots.Count > 16) _snapshots.Clear();
            _snapshots[key] = snapshot;
            return snapshot;
        }
    }

    private static string GetManifestStamp(string manifestPath)
    {
        if (!File.Exists(manifestPath)) return "missing";
        var info = new FileInfo(manifestPath);
        return $"{info.Length}:{info.LastWriteTimeUtc.Ticks}";
    }

    private void LogProjectDependencyState(
        string? projectDirectory,
        VeyraManifest? manifest,
        DependencyResolution? resolution,
        IReadOnlyList<string> references)
    {
        if (projectDirectory is null)
        {
            _log.WriteLine($"[veyra-lsp] project root: <not found> (workspace root='{_workspaceRoot ?? "<none>"}' open files={_open.Count})");
            return;
        }
        var manifestPath = Path.Combine(projectDirectory, VeyraManifest.FileName);
        _log.WriteLine($"[veyra-lsp] project root: {projectDirectory}");
        _log.WriteLine($"[veyra-lsp] manifest: {manifestPath} ({(File.Exists(manifestPath) ? "found" : "missing")})");
        if (manifest is null)
        {
            _log.WriteLine("[veyra-lsp] manifest load: failed or manifest is missing");
            return;
        }
        _log.WriteLine($"[veyra-lsp] target framework: {manifest.TargetFramework}");
        var dependencyList = manifest.Dependencies.Count == 0
            ? "<none>"
            : string.Join(", ", manifest.Dependencies.OrderBy(d => d.Key, StringComparer.OrdinalIgnoreCase).Select(d => $"{d.Key}@{d.Value}"));
        _log.WriteLine($"[veyra-lsp] declared dependencies: {dependencyList}");
        var assetsPath = PackageManager.ProjectAssetsPath(projectDirectory);
        var lockPath = Path.Combine(projectDirectory, PackageManager.LockFileName);
        _log.WriteLine($"[veyra-lsp] nuget assets: {assetsPath} ({(File.Exists(assetsPath) ? "found" : "missing")})");
        _log.WriteLine($"[veyra-lsp] lock file: {lockPath} ({(File.Exists(lockPath) ? "found" : "missing")})");
        var packageFolders = resolution?.PackageFolders ?? PackageManager.ReadPackageFolders(projectDirectory);
        _log.WriteLine("[veyra-lsp] package folders: " + (packageFolders.Count == 0 ? "<none>" : string.Join(", ", packageFolders)));
        if (resolution is not null)
        {
            _log.WriteLine($"[veyra-lsp] assets target: {resolution.AssetsTarget ?? "<none>"}");
            _log.WriteLine($"[veyra-lsp] reference source: {(resolution.ReferenceSource.Length == 0 ? "<none>" : resolution.ReferenceSource)}");
            if (resolution.LockAssemblies.Count == 0)
            {
                _log.WriteLine("[veyra-lsp] lock assemblies: <none>");
            }
            else
            {
                foreach (var assembly in resolution.LockAssemblies)
                    _log.WriteLine($"[veyra-lsp] lock assembly: {assembly} ({(File.Exists(assembly) ? "exists" : "missing")})");
            }
            if (resolution.AssetsCompileAssemblies.Count == 0)
            {
                _log.WriteLine("[veyra-lsp] assets compile assemblies: <none>");
            }
            else
            {
                foreach (var assembly in resolution.AssetsCompileAssemblies)
                    _log.WriteLine($"[veyra-lsp] assets compile assembly: {assembly} ({(File.Exists(assembly) ? "exists" : "missing")})");
            }
        }
        if (manifest.Dependencies.Count == 0)
        {
            _log.WriteLine("[veyra-lsp] restore status: not required (no declared dependencies)");
        }
        else if (resolution is null)
        {
            _log.WriteLine("[veyra-lsp] restore status: failed (dependency resolution did not run)");
        }
        else
        {
            var errors = resolution.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
            _log.WriteLine($"[veyra-lsp] restore status: {(resolution.HasErrors ? "failed" : "ok")}" +
                (errors.Count > 0 ? $"; errors: {string.Join(" | ", errors.Select(e => $"{e.Code}: {e.Message}"))}" : ""));
        }
        _log.WriteLine($"[veyra-lsp] resolved project references: {references.Count}");
        foreach (var reference in references)
        {
            var fileName = Path.GetFileName(reference);
            _log.WriteLine($"[veyra-lsp] resolved assembly: {fileName} -> {reference} ({(File.Exists(reference) ? "exists" : "missing")})");
        }
        var raylibAssembly = references.FirstOrDefault(r =>
        {
            var name = Path.GetFileName(r);
            return name.Equals("Raylib_cs.dll", StringComparison.OrdinalIgnoreCase) ||
                   name.Equals("Raylib-cs.dll", StringComparison.OrdinalIgnoreCase);
        });
        _log.WriteLine($"[veyra-lsp] Raylib_cs.dll discovered: {(raylibAssembly is null ? "no" : $"yes -> {raylibAssembly}")}");
    }

    private static void CollectNamespaces(IEnumerable<Declaration> declarations, HashSet<string> namespaces)
    {
        foreach (var decl in declarations)
        {
            if (decl is NamespaceDeclaration ns)
            {
                namespaces.Add(ns.Name);
                CollectNamespaces(ns.Declarations, namespaces);
            }
        }
    }

    public static string Hash(string text)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(text));
        return Convert.ToHexString(bytes);
    }
}

public sealed class JsonContentChange
{
    public LspRange? Range { get; set; }
    public string Text { get; set; } = "";
}
