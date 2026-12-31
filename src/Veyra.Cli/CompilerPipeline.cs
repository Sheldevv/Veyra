using Microsoft.CodeAnalysis;
using Veyra.CodeGen;
using Veyra.Core;
using Veyra.Core.Configuration;
using Veyra.Core.Diagnostics;
using Veyra.Core.Syntax;
using Veyra.IR;
using Veyra.Parsing;
using Veyra.Profiles;
using Veyra.Semantics;

namespace Veyra.Cli;

public sealed class PipelineOptions
{
    public string? SourceFile { get; set; }
    public string? ProjectDirectory { get; set; }
    public string? OutputDirectory { get; set; }
    public string? AssemblyName { get; set; }
    public bool TranspileOnly { get; set; }
    public bool CheckOnly { get; set; }
    public string? ConfigurationOverride { get; set; }
    /// <summary>Optional directory where the generated C# source is preserved.</summary>
    public string? CodeGenDirectory { get; set; }
    public IReadOnlyList<string> ReferencePaths { get; init; } = Array.Empty<string>();
    public string? RuntimeAssemblyPath { get; set; }
    public string? ProfileOverride { get; set; }
}

public sealed class PipelineResult
{
    public bool Success { get; set; }
    public DiagnosticBag Diagnostics { get; } = new();
    public Veyra.Semantics.SemanticModel? Model { get; set; }
    public IrModule? Module { get; set; }
    public string? GeneratedSource { get; set; }
    public CSharpCompileResult? Compilation { get; set; }
    public string? OutputAssemblyPath { get; set; }
    public string? BuildDirectory { get; set; }
    public VeyraManifest? Manifest { get; set; }
    public string? ProjectDirectory { get; set; }
    public LanguageProfile? Profile { get; set; }
    public List<string> SourceFiles { get; } = new();
    public List<string> References { get; } = new();
    public string AssemblyName { get; set; } = "Program";
    /// <summary>True when the frontend and code generation result came from the compilation cache.</summary>
    public bool FromCache { get; set; }
    public string? CacheKey { get; set; }
    /// <summary>Files whose content differs from the previous cached compilation.</summary>
    public int ChangedFiles { get; set; }
    /// <summary>Files whose content matches the previous cached compilation.</summary>
    public int ReusedFiles { get; set; }
    /// <summary>Native runtime assets from restored packages that match the target runtime.</summary>
    public List<string> NativeAssetPaths { get; } = new();
    /// <summary>Project assets discovered from <c>[assets]</c> in the manifest.</summary>
    public List<AssetFile> Assets { get; } = new();
}

/// <summary>Runs the full Veyra compiler pipeline: parse → semantics → IR → C# → Roslyn.</summary>
public static class CompilerPipeline
{
    public static string RuntimeAssemblyPath => Path.Combine(AppContext.BaseDirectory, "Veyra.Runtime.dll");

    public static string? FindProjectRoot(string startDirectory)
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

    public static PipelineResult Compile(PipelineOptions options)
    {
        var result = new PipelineResult();
        var diagnostics = result.Diagnostics;

        string? projectDirectory = options.ProjectDirectory;
        VeyraManifest? manifest = null;
        if (projectDirectory is null)
        {
            if (options.SourceFile is not null)
            {
                var fullSource = Path.GetFullPath(options.SourceFile);
                projectDirectory = FindProjectRoot(Path.GetDirectoryName(fullSource)!);
            }
            else
            {
                projectDirectory = FindProjectRoot(Directory.GetCurrentDirectory());
            }
        }
        var explicitProject = projectDirectory is not null;
        projectDirectory ??= options.SourceFile is not null ? Path.GetDirectoryName(Path.GetFullPath(options.SourceFile))! : Directory.GetCurrentDirectory();
        result.ProjectDirectory = projectDirectory;
        var manifestPath = Path.Combine(projectDirectory, VeyraManifest.FileName);
        if (File.Exists(manifestPath))
        {
            manifest = VeyraManifest.Load(manifestPath, diagnostics);
            result.Manifest = manifest;
            if (manifest is null) return Fail(result);
            if (!string.IsNullOrWhiteSpace(options.ConfigurationOverride)) manifest.Configuration = options.ConfigurationOverride!;
            result.Assets.AddRange(AssetManager.Discover(projectDirectory, manifest, diagnostics));
            if (diagnostics.HasErrors) return Fail(result);
        }
        else if (options.SourceFile is null)
        {
            diagnostics.Error("VEY5200", $"No {VeyraManifest.FileName} found in '{projectDirectory}' or any parent directory. Run 'veyra new' or 'veyra init' first.", SourceSpan.Synthetic());
            return Fail(result);
        }

        var profileName = options.ProfileOverride ?? manifest?.Profile ?? "Default";
        var registry = new ProfileRegistry(File.Exists(manifestPath) ? projectDirectory : null);
        foreach (var d in registry.LoadDiagnostics) diagnostics.Add(d);
        var profile = registry.Resolve(profileName, diagnostics);
        if (profile is null) return Fail(result);
        result.Profile = profile;

        // Collect source files.
        var files = new List<string>();
        if (options.SourceFile is not null)
        {
            var full = Path.GetFullPath(options.SourceFile);
            if (!File.Exists(full))
            {
                diagnostics.Error("VEY5201", $"Source file '{options.SourceFile}' was not found.", SourceSpan.Synthetic());
                return Fail(result);
            }
            files.Add(full);
        }
        else
        {
            var sourceDirectories = manifest!.Sources.Count > 0 ? manifest.Sources : new List<string> { "." };
            foreach (var relative in sourceDirectories)
            {
                var directory = Path.GetFullPath(Path.Combine(projectDirectory, relative));
                if (!Directory.Exists(directory))
                {
                    diagnostics.Warning("VEY5202", $"Source directory '{relative}' does not exist.", SourceSpan.Synthetic());
                    continue;
                }
                files.AddRange(Directory.EnumerateFiles(directory, "*.vey", SearchOption.AllDirectories).Select(Path.GetFullPath));
            }
            files = files.Distinct(StringComparer.Ordinal).OrderBy(f => f, StringComparer.Ordinal).ToList();
            if (!string.IsNullOrWhiteSpace(manifest.Entry))
            {
                var entryPath = Path.GetFullPath(Path.Combine(projectDirectory, manifest.Entry!));
                if (!File.Exists(entryPath))
                {
                    diagnostics.Error("VEY5203", $"Entry file '{manifest.Entry}' was not found in the project.", SourceSpan.Synthetic());
                    return Fail(result);
                }
                files.Remove(entryPath);
                files.Insert(0, entryPath);
            }
            if (files.Count == 0)
            {
                diagnostics.Error("VEY5204", $"No .vey source files were found for project '{manifest.ProjectName}'.", SourceSpan.Synthetic());
                return Fail(result);
            }
        }
        result.SourceFiles.AddRange(files);

        // Restore packages if the project has dependencies.
        var references = new List<string>(options.ReferencePaths);
        if (manifest is not null && manifest.Dependencies.Count > 0)
        {
            references.AddRange(PackageManager.RestoreIfNeeded(projectDirectory, manifest, diagnostics));
        }
        if (diagnostics.HasErrors) return Fail(result);
        if (manifest is not null && manifest.Dependencies.Count > 0 && !string.IsNullOrEmpty(projectDirectory))
        {
            result.NativeAssetPaths.AddRange(PackageManager.CollectNativeAssets(projectDirectory, SdkBuild.CurrentHostRuntime()));
        }

        // Incremental compilation cache. Project builds are keyed by the content hash of every input.
        var runtimePath = options.RuntimeAssemblyPath ?? RuntimeAssemblyPath;
        var cacheable = manifest is not null && options.SourceFile is null && !string.IsNullOrEmpty(projectDirectory);
        var cacheFiles = new Dictionary<string, string>(StringComparer.Ordinal);
        var cacheKey = "";
        var cacheAssemblyName = SanitizeAssemblyName(options.AssemblyName ?? manifest?.ProjectName ?? files[0]);
        if (cacheable)
        {
            cacheFiles = HashProjectFiles(projectDirectory!, files);
            foreach (var asset in result.Assets)
                cacheFiles[asset.SourcePath] = CompilationCache.HashFile(asset.SourcePath);
            cacheKey = CompilationCache.ComputeKey(
                projectDirectory!,
                manifestPath,
                profileName,
                options.ConfigurationOverride ?? manifest!.Configuration,
                cacheAssemblyName,
                manifest!.IsLibrary,
                options.CheckOnly,
                runtimePath,
                references,
                cacheFiles);
            result.CacheKey = cacheKey;
            var entry = CompilationCache.TryLoad(projectDirectory!, cacheKey);
            if (entry is not null && (!options.CheckOnly || entry.IsCheck) &&
                (!options.TranspileOnly || entry.GeneratedSource is not null))
            {
                foreach (var d in entry.Diagnostics) diagnostics.Add(d.ToDiagnostic());
                if (entry.Success && !diagnostics.HasErrors)
                {
                    result.FromCache = true;
                    result.AssemblyName = cacheAssemblyName;
                    result.References.AddRange(references);
                    var stats = CompilationCache.CompareWithLatest(projectDirectory!, cacheFiles);
                    result.ChangedFiles = stats.Changed;
                    result.ReusedFiles = stats.Reused;
                    if (options.CheckOnly)
                    {
                        result.Success = true;
                        return result;
                    }
                    if (entry.GeneratedSource is not null)
                    {
                        result.GeneratedSource = entry.GeneratedSource;
                        if (options.TranspileOnly)
                        {
                            result.Success = true;
                            return result;
                        }
                        var cachedCodeOptions = new CodeGenOptions
                        {
                            AssemblyName = cacheAssemblyName,
                            RuntimeAssemblyPath = File.Exists(runtimePath) ? runtimePath : "",
                            ReferencePaths = references,
                            NativeAssetPaths = result.NativeAssetPaths,
                            EmbeddedAssets = result.Assets.Select(a => new EmbeddedAsset(a.Key, a.SourcePath)).ToList(),
                            EmitExecutable = !manifest!.IsLibrary,
                            Optimization = manifest.IsRelease == true ? OptimizationLevel.Release : OptimizationLevel.Debug,
                        };
                        var cachedCompiler = new CSharpCompilerService();
                        var cachedCompilation = cachedCompiler.CompileSource(entry.GeneratedSource, cachedCodeOptions);
                        result.GeneratedSource = cachedCompilation.Source;
                        result.Compilation = cachedCompilation;
                        if (!cachedCompilation.Success)
                        {
                            foreach (var error in cachedCompilation.Errors)
                                diagnostics.Add(new Veyra.Core.Diagnostics.Diagnostic("VEY5300", Veyra.Core.Diagnostics.DiagnosticSeverity.Error, $"Generated C# failed to compile: {error}", SourceSpan.Synthetic()));
                            return Fail(result);
                        }
                        var cachedOutput = options.OutputDirectory ?? Path.Combine(projectDirectory!, "build", (options.ConfigurationOverride ?? manifest!.Configuration).ToLowerInvariant());
                        if (!manifest!.IsLibrary)
                        {
                            cachedCompiler.WriteExecutable(cachedCompilation, cachedCodeOptions, cachedOutput);
                            result.OutputAssemblyPath = Path.Combine(cachedOutput, cacheAssemblyName + ".dll");
                        }
                        else
                        {
                            Directory.CreateDirectory(cachedOutput);
                            var dllPath = Path.Combine(cachedOutput, cacheAssemblyName + ".dll");
                            File.WriteAllBytes(dllPath, cachedCompilation.AssemblyBytes!);
                            result.OutputAssemblyPath = dllPath;
                        }
                        result.BuildDirectory = cachedOutput;
                        result.Success = true;
                        return result;
                    }
                }
                // A hit without a usable payload is treated as a miss.
                diagnostics.Truncate(0);
            }
        }

        // Parse all files, resolve local file imports and build the module dependency graph.
        var combined = new CompilationUnit(SourceSpan.Synthetic(), projectDirectory);
        var importSourceDirectories = manifest is not null ? manifest.Sources : new List<string> { "." };
        var parsedByPath = new Dictionary<string, ParseResult>(StringComparer.Ordinal);
        var importEdges = new Dictionary<string, List<(string Target, ImportDirective Directive)>>(StringComparer.Ordinal);
        var pending = new Queue<string>();
        foreach (var file in files) pending.Enqueue(file);
        var orderedFiles = new List<string>(files);
        while (pending.Count > 0)
        {
            var file = pending.Dequeue();
            if (parsedByPath.ContainsKey(file)) continue;
            string text;
            try
            {
                text = File.ReadAllText(file);
            }
            catch (IOException ex)
            {
                diagnostics.Error("VEY5205", $"Cannot read '{file}': {ex.Message}", SourceSpan.Synthetic());
                return Fail(result);
            }
            var parsed = ParserFactory.Parse(new SourceText(text, file), profile);
            foreach (var d in parsed.Diagnostics) diagnostics.Add(d);
            parsedByPath[file] = parsed;
            var edges = new List<(string Target, ImportDirective Directive)>();
            importEdges[file] = edges;
            foreach (var import in parsed.Unit.Imports)
            {
                if (import.Kind != ImportKind.LocalFile) continue;
                var resolvedPath = ResolveLocalImport(file, import.Target, projectDirectory, importSourceDirectories);
                if (resolvedPath is null)
                {
                    diagnostics.Error("VEY5206", $"Imported file '{import.Target}' was not found. Looked next to '{Path.GetFileName(file)}', in the project directory, and in the configured source directories.", import.Span);
                    continue;
                }
                edges.Add((resolvedPath, import));
                if (!parsedByPath.ContainsKey(resolvedPath) && !orderedFiles.Contains(resolvedPath))
                {
                    orderedFiles.Add(resolvedPath);
                    pending.Enqueue(resolvedPath);
                }
            }
        }
        files = orderedFiles;
        result.SourceFiles.Clear();
        result.SourceFiles.AddRange(files);
        if (diagnostics.HasErrors) return Fail(result);

        // Detect import cycles across the module graph.
        var visitState = new Dictionary<string, int>(StringComparer.Ordinal);
        var stack = new List<string>();
        void Visit(string file)
        {
            visitState[file] = 1;
            stack.Add(file);
            foreach (var (target, directive) in importEdges[file])
            {
                if (!visitState.TryGetValue(target, out var state) || state == 0)
                {
                    Visit(target);
                }
                else if (state == 1)
                {
                    var start = stack.IndexOf(target);
                    var cycle = stack.Skip(start).Select(Path.GetFileName).Append(Path.GetFileName(target));
                    diagnostics.Error("VEY5207", $"Circular import detected: {string.Join(" -> ", cycle)}.", directive.Span);
                }
            }
            stack.RemoveAt(stack.Count - 1);
            visitState[file] = 2;
        }
        foreach (var file in files)
        {
            if (!visitState.TryGetValue(file, out var state) || state == 0) Visit(file);
        }
        if (diagnostics.HasErrors) return Fail(result);

        foreach (var file in files)
        {
            var parsed = parsedByPath[file];
            combined.Imports.AddRange(parsed.Unit.Imports);
            combined.Usings.AddRange(parsed.Unit.Usings);
            combined.Declarations.AddRange(parsed.Unit.Declarations);
        }
        foreach (var file in files)
        {
            var parsed = parsedByPath[file];
            combined.TopLevelStatements.AddRange(parsed.Unit.TopLevelStatements);
        }

        // Semantic analysis.
        var semanticOptions = new SemanticOptions
        {
            ReferencePaths = references,
            RuntimeAssemblyPath = File.Exists(runtimePath) ? runtimePath : null,
            ScopeMappings = profile.ScopeMappings,
            NativeIncludeDirectories = new[] { projectDirectory, Path.Combine(projectDirectory, "native"), Path.Combine(projectDirectory, "include") },
            BaseDirectory = projectDirectory,
        };
        var semanticModel = SemanticAnalyzer.Analyze(combined, diagnostics, semanticOptions);
        result.Model = semanticModel;
        if (diagnostics.HasErrors) return Fail(result);
        if (options.CheckOnly)
        {
            result.AssemblyName = cacheAssemblyName;
            result.Success = true;
            if (cacheable)
            {
                var stats = CompilationCache.CompareWithLatest(projectDirectory!, cacheFiles);
                result.ChangedFiles = stats.Changed;
                result.ReusedFiles = stats.Reused;
                CompilationCache.Save(projectDirectory!, cacheKey, new CacheEntry
                {
                    Success = true,
                    IsCheck = true,
                    Diagnostics = diagnostics.Items.Select(CachedDiagnostic.From).ToList(),
                    Files = cacheFiles,
                    AssemblyName = cacheAssemblyName,
                });
            }
            return result;
        }

        // Canonical IR.
        var assemblyName = SanitizeAssemblyName(options.AssemblyName ?? manifest?.ProjectName ?? Path.GetFileNameWithoutExtension(files[0]));
        result.References.AddRange(references);
        result.AssemblyName = assemblyName;
        var module = IrBuilder.Lower(combined, semanticModel, assemblyName, emitEntryPoint: !(manifest?.IsLibrary ?? false));
        result.Module = module;
        var codeOptions = new CodeGenOptions
        {
            AssemblyName = assemblyName,
            RuntimeAssemblyPath = File.Exists(runtimePath) ? runtimePath : "",
            ReferencePaths = references,
            NativeAssetPaths = result.NativeAssetPaths,
            EmbeddedAssets = result.Assets.Select(a => new EmbeddedAsset(a.Key, a.SourcePath)).ToList(),
            EmitExecutable = module.EmitEntryPoint,
            Optimization = manifest?.IsRelease == true ? OptimizationLevel.Release : OptimizationLevel.Debug,
        };

        if (options.TranspileOnly)
        {
            result.GeneratedSource = new CSharpCodeGenerator().Generate(module);
            result.Success = true;
            if (cacheable)
            {
                var stats = CompilationCache.CompareWithLatest(projectDirectory!, cacheFiles);
                result.ChangedFiles = stats.Changed;
                result.ReusedFiles = stats.Reused;
                CompilationCache.Save(projectDirectory!, cacheKey, new CacheEntry
                {
                    Success = true,
                    GeneratedSource = result.GeneratedSource,
                    Diagnostics = diagnostics.Items.Select(CachedDiagnostic.From).ToList(),
                    Files = cacheFiles,
                    AssemblyName = assemblyName,
                });
            }
            return result;
        }

        var compiler = new CSharpCompilerService();
        var compilation = compiler.Compile(module, codeOptions);
        result.GeneratedSource = compilation.Source;
        result.Compilation = compilation;
        if (!compilation.Success)
        {
            foreach (var error in compilation.Errors)
                diagnostics.Add(new Veyra.Core.Diagnostics.Diagnostic("VEY5300", Veyra.Core.Diagnostics.DiagnosticSeverity.Error, $"Generated C# failed to compile: {error}", SourceSpan.Synthetic()));
            return Fail(result);
        }

        var outputDirectory = options.OutputDirectory ?? Path.Combine(projectDirectory, "build", (manifest?.Configuration ?? "Debug").ToLowerInvariant());
        if (module.EmitEntryPoint)
        {
            compiler.WriteExecutable(compilation, codeOptions, outputDirectory);
            result.OutputAssemblyPath = Path.Combine(outputDirectory, assemblyName + ".dll");
        }
        else
        {
            Directory.CreateDirectory(outputDirectory);
            var dllPath = Path.Combine(outputDirectory, assemblyName + ".dll");
            File.WriteAllBytes(dllPath, compilation.AssemblyBytes!);
            result.OutputAssemblyPath = dllPath;
        }
        result.BuildDirectory = outputDirectory;
        if (!string.IsNullOrWhiteSpace(options.CodeGenDirectory))
        {
            Directory.CreateDirectory(options.CodeGenDirectory!);
            File.WriteAllText(Path.Combine(options.CodeGenDirectory!, assemblyName + ".cs"), compilation.Source);
        }
        if (cacheable)
        {
            var stats = CompilationCache.CompareWithLatest(projectDirectory!, cacheFiles);
            result.ChangedFiles = stats.Changed;
            result.ReusedFiles = stats.Reused;
            CompilationCache.Save(projectDirectory!, cacheKey, new CacheEntry
            {
                Success = true,
                GeneratedSource = compilation.Source,
                Diagnostics = diagnostics.Items.Select(CachedDiagnostic.From).ToList(),
                Files = cacheFiles,
                AssemblyName = assemblyName,
            });
        }
        result.Success = true;
        return result;
    }

    /// <summary>Hashes every project source file plus local-import targets outside the source directories.</summary>
    private static Dictionary<string, string> HashProjectFiles(string projectDirectory, IEnumerable<string> files)
    {
        var all = new List<string>(files);
        try
        {
            foreach (var file in Directory.EnumerateFiles(projectDirectory, "*.vey", SearchOption.AllDirectories))
            {
                var relative = Path.GetRelativePath(projectDirectory, file);
                var first = relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)[0];
                if (first is "build" or "obj" or "bin" or ".git" or ".veyra") continue;
                all.Add(Path.GetFullPath(file));
            }
        }
        catch (IOException)
        {
            // Fall back to the known source files.
        }
        catch (UnauthorizedAccessException)
        {
            // Fall back to the known source files.
        }
        return CompilationCache.HashFiles(all.Distinct(StringComparer.Ordinal));
    }

    private static PipelineResult Fail(PipelineResult result)
    {
        result.Success = false;
        return result;
    }

    /// <summary>Resolves a local <c>import "file.vey"</c> path relative to the importing file, the project root and the source directories.</summary>
    public static string? ResolveLocalImport(string importingFile, string target, string projectDirectory, IReadOnlyList<string> sourceDirectories)
    {
        var normalized = target.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar);
        var candidates = new List<string>();
        var importingDirectory = Path.GetDirectoryName(Path.GetFullPath(importingFile));
        if (!string.IsNullOrEmpty(importingDirectory)) candidates.Add(Path.GetFullPath(Path.Combine(importingDirectory, normalized)));
        if (Path.IsPathRooted(normalized)) candidates.Add(Path.GetFullPath(normalized));
        candidates.Add(Path.GetFullPath(Path.Combine(projectDirectory, normalized)));
        foreach (var relative in sourceDirectories)
        {
            candidates.Add(Path.GetFullPath(Path.Combine(projectDirectory, relative, normalized)));
        }
        foreach (var candidate in candidates.Distinct(StringComparer.Ordinal))
        {
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    public static string SanitizeAssemblyName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "Program";
        var invalid = Path.GetInvalidFileNameChars();
        var chars = name.Trim().Select(c => invalid.Contains(c) || c == ' ' ? '_' : c).ToArray();
        var result = new string(chars);
        if (result.Length == 0) return "Program";
        if (char.IsDigit(result[0])) result = "_" + result;
        return result;
    }
}
