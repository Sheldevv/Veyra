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

        // Parse all files and merge into one compilation unit.
        var combined = new CompilationUnit(SourceSpan.Synthetic(), projectDirectory);
        var parsedFiles = new List<ParseResult>();
        foreach (var file in files)
        {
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
            parsedFiles.Add(parsed);
        }
        if (diagnostics.HasErrors) return Fail(result);
        foreach (var parsed in parsedFiles)
        {
            combined.Imports.AddRange(parsed.Unit.Imports);
            combined.Declarations.AddRange(parsed.Unit.Declarations);
        }
        foreach (var parsed in parsedFiles)
        {
            combined.TopLevelStatements.AddRange(parsed.Unit.TopLevelStatements);
        }

        // Semantic analysis.
        var runtimePath = options.RuntimeAssemblyPath ?? RuntimeAssemblyPath;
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
            result.Success = true;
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
            EmitExecutable = module.EmitEntryPoint,
            Optimization = manifest?.IsRelease == true ? OptimizationLevel.Release : OptimizationLevel.Debug,
        };

        if (options.TranspileOnly)
        {
            result.GeneratedSource = new CSharpCodeGenerator().Generate(module);
            result.Success = true;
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
        result.Success = true;
        return result;
    }

    private static PipelineResult Fail(PipelineResult result)
    {
        result.Success = false;
        return result;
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
