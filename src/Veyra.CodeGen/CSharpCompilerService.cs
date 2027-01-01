using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Veyra.IR;

namespace Veyra.CodeGen;

/// <summary>One project asset to embed as a manifest resource and copy next to the application.</summary>
public sealed record EmbeddedAsset(string Key, string SourcePath);

public sealed class CodeGenOptions
{
    public string AssemblyName { get; set; } = "Program";
    /// <summary>Path to Veyra.Runtime.dll that generated programs reference and load.</summary>
    public string RuntimeAssemblyPath { get; set; } = "";
    /// <summary>Extra .NET assembly references (restored packages).</summary>
    public IReadOnlyList<string> ReferencePaths { get; init; } = Array.Empty<string>();
    /// <summary>Native runtime assets from restored packages to copy next to the application.</summary>
    public IReadOnlyList<string> NativeAssetPaths { get; init; } = Array.Empty<string>();
    /// <summary>Project assets embedded as <c>veyra.assets/&lt;key&gt;</c> resources and copied next to the application.</summary>
    public IReadOnlyList<EmbeddedAsset> EmbeddedAssets { get; init; } = Array.Empty<EmbeddedAsset>();
    public bool EmitExecutable { get; set; } = true;
    public OptimizationLevel Optimization { get; set; } = OptimizationLevel.Release;
}

public sealed class CSharpCompileResult
{
    public string Source { get; set; } = "";
    public List<string> Errors { get; } = new();
    public byte[]? AssemblyBytes { get; set; }
    public bool Success => Errors.Count == 0 && AssemblyBytes is not null;
}

/// <summary>Generates C# source from IR and compiles it with Roslyn.</summary>
public sealed class CSharpCompilerService
{
    public string GenerateSource(IrModule module) => new CSharpCodeGenerator().Generate(module);

    public CSharpCompileResult Compile(IrModule module, CodeGenOptions options)
    {
        var source = new CSharpCodeGenerator().Generate(module);
        return CompileSource(source, options);
    }

    /// <summary>Compiles already-generated C# source (for example from the compilation cache).</summary>
    public CSharpCompileResult CompileSource(string source, CodeGenOptions options)
    {
        var result = new CSharpCompileResult { Source = source };
        var parseOptions = new CSharpParseOptions(LanguageVersion.Latest);
        var tree = CSharpSyntaxTree.ParseText(source, parseOptions, path: options.AssemblyName + ".cs", encoding: Encoding.UTF8);
        var references = CollectReferences(options);
        var compilation = CSharpCompilation.Create(
            options.AssemblyName,
            new[] { tree },
            references,
            new CSharpCompilationOptions(
                options.EmitExecutable ? OutputKind.ConsoleApplication : OutputKind.DynamicallyLinkedLibrary,
                optimizationLevel: options.Optimization,
                allowUnsafe: true,
                nullableContextOptions: NullableContextOptions.Disable,
                concurrentBuild: false));

        using var peStream = new MemoryStream();
        var resources = new List<ResourceDescription>();
        foreach (var asset in options.EmbeddedAssets)
        {
            if (string.IsNullOrWhiteSpace(asset.Key) || !File.Exists(asset.SourcePath)) continue;
            var path = asset.SourcePath;
            var resourceName = "veyra.assets/" + asset.Key.Replace('\\', '/');
            resources.Add(new ResourceDescription(resourceName, () => File.OpenRead(path), isPublic: true));
        }
        var emitResult = resources.Count > 0
            ? compilation.Emit(peStream, manifestResources: resources)
            : compilation.Emit(peStream);
        foreach (var diagnostic in emitResult.Diagnostics)
        {
            if (diagnostic.Severity != DiagnosticSeverity.Error) continue;
            var lineSpan = diagnostic.Location.GetLineSpan();
            var line = lineSpan.StartLinePosition.Line + 1;
            var column = lineSpan.StartLinePosition.Character + 1;
            result.Errors.Add($"{options.AssemblyName}.cs({line},{column}): error {diagnostic.Id}: {diagnostic.GetMessage(System.Globalization.CultureInfo.InvariantCulture)}");
        }
        if (emitResult.Success) result.AssemblyBytes = peStream.ToArray();
        return result;
    }

    public static string ResolveRuntimePath(CodeGenOptions options)
    {
        if (!string.IsNullOrWhiteSpace(options.RuntimeAssemblyPath) && File.Exists(options.RuntimeAssemblyPath))
            return Path.GetFullPath(options.RuntimeAssemblyPath);
        var local = Path.Combine(AppContext.BaseDirectory, "Veyra.Runtime.dll");
        return File.Exists(local) ? local : "";
    }

    public static List<MetadataReference> CollectReferences(CodeGenOptions options)
    {
        var paths = new HashSet<string>(StringComparer.Ordinal);
        var tpa = AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") as string;
        if (!string.IsNullOrEmpty(tpa))
        {
            foreach (var path in tpa.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
                paths.Add(path);
        }
        var runtime = ResolveRuntimePath(options);
        if (runtime.Length > 0) paths.Add(runtime);
        foreach (var extra in options.ReferencePaths)
        {
            if (!string.IsNullOrWhiteSpace(extra) && File.Exists(extra)) paths.Add(Path.GetFullPath(extra));
        }
        var references = new List<MetadataReference>();
        foreach (var path in paths)
        {
            try
            {
                references.Add(MetadataReference.CreateFromFile(path));
            }
            catch
            {
                // Ignore files that are not managed assemblies.
            }
        }
        return references;
    }

    /// <summary>Writes the compiled assembly, runtimeconfig.json, deps.json and dependency DLLs to a folder.</summary>
    public void WriteExecutable(CSharpCompileResult result, CodeGenOptions options, string outputDirectory)
    {
        if (!result.Success || result.AssemblyBytes is null)
            throw new InvalidOperationException("Cannot write an executable for an unsuccessful compilation.");
        Directory.CreateDirectory(outputDirectory);
        File.WriteAllBytes(Path.Combine(outputDirectory, options.AssemblyName + ".dll"), result.AssemblyBytes);

        var runtimePath = ResolveRuntimePath(options);
        var runtimeDir = Path.GetFullPath(System.Runtime.InteropServices.RuntimeEnvironment.GetRuntimeDirectory());
        if (runtimePath.Length > 0)
            File.Copy(runtimePath, Path.Combine(outputDirectory, "Veyra.Runtime.dll"), overwrite: true);

        var extraNames = new List<string>();
        foreach (var extra in options.ReferencePaths)
        {
            if (string.IsNullOrWhiteSpace(extra) || !File.Exists(extra)) continue;
            var full = Path.GetFullPath(extra);
            if (full.Equals(Path.GetFullPath(runtimePath), StringComparison.OrdinalIgnoreCase)) continue;
            if (full.StartsWith(runtimeDir, StringComparison.OrdinalIgnoreCase)) continue;
            var name = Path.GetFileName(full);
            if (name.Equals("Veyra.Runtime.dll", StringComparison.OrdinalIgnoreCase)) continue;
            File.Copy(full, Path.Combine(outputDirectory, name), overwrite: true);
            var simple = Path.GetFileNameWithoutExtension(name);
            if (!extraNames.Contains(simple)) extraNames.Add(simple);
        }

        foreach (var asset in options.NativeAssetPaths)
        {
            if (string.IsNullOrWhiteSpace(asset) || !File.Exists(asset)) continue;
            var destination = Path.Combine(outputDirectory, Path.GetFileName(asset));
            if (!File.Exists(destination) || new FileInfo(destination).Length != new FileInfo(asset).Length)
                File.Copy(asset, destination, overwrite: true);
        }

        foreach (var asset in options.EmbeddedAssets)
        {
            if (string.IsNullOrWhiteSpace(asset.Key) || !File.Exists(asset.SourcePath)) continue;
            var relative = asset.Key.Replace('/', Path.DirectorySeparatorChar);
            CopyFileIfChanged(asset.SourcePath, Path.Combine(outputDirectory, relative));
        }

        var runtimeConfig = "{\n" +
            "  \"runtimeOptions\": {\n" +
            "    \"tfm\": \"net10.0\",\n" +
            "    \"framework\": { \"name\": \"Microsoft.NETCore.App\", \"version\": \"10.0.0\" },\n" +
            "    \"rollForward\": \"LatestMajor\"\n" +
            "  }\n" +
            "}\n";
        File.WriteAllText(Path.Combine(outputDirectory, options.AssemblyName + ".runtimeconfig.json"), runtimeConfig);
        File.WriteAllText(Path.Combine(outputDirectory, options.AssemblyName + ".deps.json"),
            BuildDepsJson(options.AssemblyName, runtimePath.Length > 0, extraNames));
    }

    private static void CopyFileIfChanged(string sourcePath, string destinationPath)
    {
        var source = new FileInfo(sourcePath);
        if (!source.Exists) return;
        var destination = new FileInfo(destinationPath);
        if (destination.Exists && destination.Length == source.Length && destination.LastWriteTimeUtc == source.LastWriteTimeUtc)
            return;
        Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);
        File.Copy(sourcePath, destinationPath, overwrite: true);
        try { File.SetLastWriteTimeUtc(destinationPath, source.LastWriteTimeUtc); } catch { /* best effort */ }
    }

    private static string BuildDepsJson(string appName, bool includeRuntime, List<string> extraNames)
    {
        var appKey = appName + "/1.2.0";
        var dependencies = new List<string>();
        if (includeRuntime) dependencies.Add("    \"Veyra.Runtime\": \"1.2.0\"");
        foreach (var extra in extraNames) dependencies.Add($"    \"{extra}\": \"1.2.0\"");

        var sb = new StringBuilder();
        sb.Append("{\n");
        sb.Append("  \"runtimeTarget\": { \"name\": \".NETCoreApp,Version=v10.0\" },\n");
        sb.Append("  \"compilationOptions\": {},\n");
        sb.Append("  \"targets\": {\n");
        sb.Append("    \".NETCoreApp,Version=v10.0\": {\n");
        sb.Append($"      \"{appKey}\": {{\n");
        if (dependencies.Count > 0)
        {
            sb.Append("        \"dependencies\": {\n");
            sb.Append(string.Join(",\n", dependencies));
            sb.Append("\n        },\n");
        }
        sb.Append($"        \"runtime\": {{ \"{appName}.dll\": {{}} }}\n");
        sb.Append("      }");
        if (includeRuntime)
        {
            sb.Append(",\n      \"Veyra.Runtime/1.2.0\": {\n        \"runtime\": { \"Veyra.Runtime.dll\": {} }\n      }");
        }
        foreach (var extra in extraNames)
        {
            sb.Append($",\n      \"{extra}/1.2.0\": {{\n        \"runtime\": {{ \"{extra}.dll\": {{}} }}\n      }}");
        }
        sb.Append("\n    }\n  },\n");
        sb.Append("  \"libraries\": {\n");
        var libraries = new List<string> { $"    \"{appKey}\": {{ \"type\": \"project\", \"serviceable\": false, \"sha512\": \"\" }}" };
        if (includeRuntime) libraries.Add("    \"Veyra.Runtime/1.2.0\": { \"type\": \"project\", \"serviceable\": false, \"sha512\": \"\" }");
        foreach (var extra in extraNames)
            libraries.Add($"    \"{extra}/1.2.0\": {{ \"type\": \"project\", \"serviceable\": false, \"sha512\": \"\" }}");
        sb.Append(string.Join(",\n", libraries));
        sb.Append("\n  }\n}\n");
        return sb.ToString();
    }
}
