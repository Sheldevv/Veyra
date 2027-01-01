using System.Diagnostics;
using System.Security;
using System.Text;
using Veyra.Core.Configuration;

namespace Veyra.Cli;

/// <summary>Options for building a generated C# project with the .NET SDK.</summary>
public sealed class SdkBuildOptions
{
    public string Configuration { get; set; } = "Debug";
    public string OutputDirectory { get; set; } = "";
    public string StagingDirectory { get; set; } = "";
    public string? RuntimeIdentifier { get; set; }
    public bool? SelfContained { get; set; }
    public bool SingleFile { get; set; }
    public bool Aot { get; set; }
    public bool Publish { get; set; }
    public bool Optimize { get; set; }
}

/// <summary>Builds and publishes generated Veyra applications through the .NET SDK so real apphosts are produced.</summary>
public static class SdkBuild
{
    /// <summary>Official .NET Runtime Identifiers accepted by <c>veyra publish --runtime</c>.</summary>
    public static readonly string[] SupportedRuntimes =
    {
        "win-x64", "win-x86", "win-arm64",
        "linux-x64", "linux-arm64", "linux-arm", "linux-musl-x64", "linux-musl-arm64",
        "osx-x64", "osx-arm64",
    };

    public static bool IsSupportedRuntime(string runtime) =>
        SupportedRuntimes.Contains(runtime, StringComparer.OrdinalIgnoreCase);

    /// <summary>Runtimes published by <c>veyra publish --runtime all</c>.</summary>
    public static readonly string[] AllRuntimes =
    {
        "win-x64", "win-arm64", "linux-x64", "linux-arm64", "osx-x64", "osx-arm64",
    };

    public static string CurrentHostRuntime()
    {
        var architecture = System.Runtime.InteropServices.RuntimeInformation.OSArchitecture switch
        {
            System.Runtime.InteropServices.Architecture.Arm64 => "arm64",
            System.Runtime.InteropServices.Architecture.X86 => "x86",
            System.Runtime.InteropServices.Architecture.Arm => "arm",
            _ => "x64",
        };
        if (OperatingSystem.IsWindows()) return "win-" + architecture;
        if (OperatingSystem.IsMacOS()) return "osx-" + architecture;
        if (OperatingSystem.IsLinux()) return "linux-" + architecture;
        return "linux-" + architecture;
    }

    public static string HostExecutablePath(string outputDirectory, string assemblyName, string? runtimeIdentifier = null)
    {
        var windows = runtimeIdentifier is not null
            ? runtimeIdentifier.StartsWith("win-", StringComparison.OrdinalIgnoreCase)
            : OperatingSystem.IsWindows();
        return Path.Combine(outputDirectory, windows ? assemblyName + ".exe" : assemblyName);
    }

    public static string ManagedAssemblyPath(string outputDirectory, string assemblyName) =>
        Path.Combine(outputDirectory, assemblyName + ".dll");

    private static string BuildProjectXml(PipelineResult result, VeyraManifest manifest, SdkBuildOptions options, IReadOnlyList<string> nativeAssets)
    {
        var references = new StringBuilder();
        var runtimeAssembly = CompilerPipeline.RuntimeAssemblyPath;
        references.AppendLine($"    <Reference Include=\"Veyra.Runtime\"><HintPath>{SecurityElement.Escape(runtimeAssembly)}</HintPath><Private>true</Private></Reference>");
        foreach (var reference in result.References)
        {
            if (!File.Exists(reference)) continue;
            var name = Path.GetFileNameWithoutExtension(reference);
            references.AppendLine($"    <Reference Include=\"{SecurityElement.Escape(name)}\"><HintPath>{SecurityElement.Escape(reference)}</HintPath><Private>true</Private></Reference>");
        }
        var singleFileBundle = options.SingleFile && !options.Aot;
        foreach (var asset in nativeAssets)
        {
            if (!File.Exists(asset)) continue;
            var fileName = Path.GetFileName(asset);
            if (singleFileBundle)
            {
                // Content items are bundled by IncludeAllContentForSelfExtract, so the published
                // single-file app never leaves loose native libraries next to the host.
                references.AppendLine($"    <Content Include=\"{SecurityElement.Escape(asset)}\" Link=\"{SecurityElement.Escape(fileName)}\" CopyToPublishDirectory=\"PreserveNewest\" />");
            }
            else
            {
                references.AppendLine($"    <None Include=\"{SecurityElement.Escape(asset)}\" Link=\"{SecurityElement.Escape(fileName)}\" CopyToOutputDirectory=\"PreserveNewest\" CopyToPublishDirectory=\"PreserveNewest\" />");
            }
        }
        foreach (var asset in result.Assets)
        {
            if (!File.Exists(asset.SourcePath)) continue;
            var resourceName = "veyra.assets/" + asset.Key.Replace('\\', '/');
            references.AppendLine($"    <EmbeddedResource Include=\"{SecurityElement.Escape(asset.SourcePath)}\" LogicalName=\"{SecurityElement.Escape(resourceName)}\" />");
            // Single-file bundles embed project assets as manifest resources and must not leave
            // loose copies next to the executable. Non-single-file and AOT outputs keep loose files.
            if (!options.SingleFile || options.Aot)
                references.AppendLine($"    <Content Include=\"{SecurityElement.Escape(asset.SourcePath)}\" Link=\"{SecurityElement.Escape(asset.Key)}\" CopyToOutputDirectory=\"PreserveNewest\" CopyToPublishDirectory=\"PreserveNewest\" />");
        }
        var debugSymbols = options.Configuration.Equals("Debug", StringComparison.OrdinalIgnoreCase);
        var properties = new StringBuilder();
        properties.AppendLine("    <OutputType>Exe</OutputType>");
        properties.AppendLine($"    <TargetFramework>{SecurityElement.Escape(manifest.TargetFramework)}</TargetFramework>");
        properties.AppendLine($"    <AssemblyName>{SecurityElement.Escape(result.AssemblyName)}</AssemblyName>");
        properties.AppendLine("    <Nullable>disable</Nullable>");
        properties.AppendLine("    <ImplicitUsings>disable</ImplicitUsings>");
        properties.AppendLine("    <LangVersion>latest</LangVersion>");
        properties.AppendLine("    <EnableDefaultCompileItems>false</EnableDefaultCompileItems>");
        properties.AppendLine("    <AllowUnsafeBlocks>true</AllowUnsafeBlocks>");
        properties.AppendLine("    <InvariantGlobalization>true</InvariantGlobalization>");
        properties.AppendLine("    <SatelliteResourceLanguages>en</SatelliteResourceLanguages>");
        properties.AppendLine("    <AllowedReferenceRelatedFileExtensions>none</AllowedReferenceRelatedFileExtensions>");
        properties.AppendLine("    <UseAppHost>true</UseAppHost>");
        properties.AppendLine("    <RollForward>LatestMajor</RollForward>");
        properties.AppendLine($"    <DebugType>{(debugSymbols ? "portable" : "none")}</DebugType>");
        properties.AppendLine($"    <DebugSymbols>{(debugSymbols ? "true" : "false")}</DebugSymbols>");
        properties.AppendLine($"    <Optimize>{(options.Optimize || !debugSymbols ? "true" : "false")}</Optimize>");
        properties.AppendLine("    <NoWarn>CS0168;CS0219;CS0414;CS0649;CS1998;CS8600;CS8601;CS8602;CS8603;CS8604;CS8618;CS8625;CS0162</NoWarn>");
        if (!string.IsNullOrWhiteSpace(options.RuntimeIdentifier))
            properties.AppendLine($"    <RuntimeIdentifier>{SecurityElement.Escape(options.RuntimeIdentifier)}</RuntimeIdentifier>");
        if (options.SelfContained is { } selfContained)
            properties.AppendLine($"    <SelfContained>{(selfContained ? "true" : "false")}</SelfContained>");
        if (options.SingleFile && !options.Aot)
        {
            properties.AppendLine("    <PublishSingleFile>true</PublishSingleFile>");
            properties.AppendLine("    <IncludeNativeLibrariesForSelfExtract>true</IncludeNativeLibrariesForSelfExtract>");
            properties.AppendLine("    <IncludeAllContentForSelfExtract>true</IncludeAllContentForSelfExtract>");
            // User applications do not need framework assemblies on disk: Roslyn is only
            // required by the compiler/LSP, which set IncludeAllContentForSelfExtract=true
            // in scripts/package-release.sh. Self-contained bundles can be compressed.
            if (options.SelfContained == true)
                properties.AppendLine("    <EnableCompressionInSingleFile>true</EnableCompressionInSingleFile>");
        }
        if (options.Aot)
        {
            properties.AppendLine("    <PublishAot>true</PublishAot>");
        }
        return "<Project Sdk=\"Microsoft.NET.Sdk\">\n" +
               "  <PropertyGroup>\n" + properties +
               "  </PropertyGroup>\n" +
               "  <ItemGroup>\n" +
               "    <Compile Include=\"Program.cs\" />\n" + references +
               "  </ItemGroup>\n" +
               "</Project>\n";
    }

    /// <summary>Runs the SDK build/publish into a staging directory and copies the result into the target directory.</summary>
    public static bool Execute(PipelineResult result, VeyraManifest manifest, SdkBuildOptions options, TextWriter output, TextWriter error, out string failureCode)
    {
        failureCode = options.Publish ? "VEY5441" : "VEY5301";
        if (string.IsNullOrWhiteSpace(options.StagingDirectory) || string.IsNullOrWhiteSpace(options.OutputDirectory))
        {
            error.WriteLine($"error {failureCode}: Missing staging or output directory.");
            return false;
        }
        Directory.CreateDirectory(options.StagingDirectory);
        var stagedOutput = Path.Combine(options.StagingDirectory, "out");
        if (Directory.Exists(stagedOutput)) Directory.Delete(stagedOutput, recursive: true);
        File.WriteAllText(Path.Combine(options.StagingDirectory, "Program.cs"), result.GeneratedSource ?? "");
        var runtimeIdentifier = options.RuntimeIdentifier ?? CurrentHostRuntime();
        var nativeAssets = !string.IsNullOrEmpty(result.ProjectDirectory)
            ? PackageManager.CollectNativeAssets(result.ProjectDirectory!, runtimeIdentifier)
            : result.NativeAssetPaths;
        var projectFile = Path.Combine(options.StagingDirectory, result.AssemblyName + ".csproj");
        File.WriteAllText(projectFile, BuildProjectXml(result, manifest, options, nativeAssets));

        var host = DotNetManager.ResolveDotNetHost(Path.GetDirectoryName(options.StagingDirectory));
        var startInfo = new ProcessStartInfo(host)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = options.StagingDirectory,
        };
        startInfo.ArgumentList.Add(options.Publish ? "publish" : "build");
        startInfo.ArgumentList.Add(projectFile);
        startInfo.ArgumentList.Add("-c");
        startInfo.ArgumentList.Add(options.Configuration);
        startInfo.ArgumentList.Add("-o");
        startInfo.ArgumentList.Add(stagedOutput);
        startInfo.ArgumentList.Add("--nologo");
        startInfo.ArgumentList.Add("-v");
        startInfo.ArgumentList.Add("quiet");
        var verb = options.Publish ? "dotnet publish" : "dotnet build";
        try
        {
            using var process = Process.Start(startInfo);
            if (process is null)
            {
                error.WriteLine($"error {failureCode}: Cannot start '{host}'.");
                return false;
            }
            var stdout = process.StandardOutput.ReadToEnd();
            var stderr = process.StandardError.ReadToEnd();
            process.WaitForExit();
            if (process.ExitCode != 0)
            {
                error.WriteLine($"error {failureCode}: {verb} failed (exit code {process.ExitCode}).");
                if (!string.IsNullOrWhiteSpace(stderr)) error.WriteLine(stderr.Trim());
                if (!string.IsNullOrWhiteSpace(stdout)) error.WriteLine(stdout.Trim());
                try { if (Directory.Exists(stagedOutput)) Directory.Delete(stagedOutput, recursive: true); } catch { /* best effort */ }
                return false;
            }
        }
        catch (Exception ex)
        {
            error.WriteLine($"error {failureCode}: Cannot run {verb} with '{host}': {ex.Message}");
            if (ex is System.ComponentModel.Win32Exception or FileNotFoundException)
                error.WriteLine("The .NET SDK was not found. Install .NET SDK 10.0, set DOTNET_ROOT, or run 'veyra dotnet install'.");
            return false;
        }

        var expectedHost = HostExecutablePath(stagedOutput, result.AssemblyName, options.RuntimeIdentifier);
        var expectedDll = ManagedAssemblyPath(stagedOutput, result.AssemblyName);
        var needsManagedDll = !options.SingleFile && !options.Aot;
        if (!File.Exists(expectedHost) || (needsManagedDll && !File.Exists(expectedDll)))
        {
            error.WriteLine($"error {failureCode}: {verb} did not produce the expected application output in '{stagedOutput}'.");
            return false;
        }
        if (!options.SingleFile && !options.Aot)
        {
            foreach (var asset in result.Assets)
            {
                var stagedAsset = Path.Combine(stagedOutput, asset.Key.Replace('/', Path.DirectorySeparatorChar));
                if (File.Exists(stagedAsset)) continue;
                error.WriteLine($"error {failureCode}: Asset '{asset.Key}' was not included in the {verb} output. Check the [assets] configuration and rebuild.");
                try { if (Directory.Exists(stagedOutput)) Directory.Delete(stagedOutput, recursive: true); } catch { /* best effort */ }
                return false;
            }
        }

        try
        {
            Directory.CreateDirectory(options.OutputDirectory);
            var stagedFiles = new HashSet<string>(StringComparer.Ordinal);
            foreach (var source in Directory.EnumerateFiles(stagedOutput, "*", SearchOption.AllDirectories))
            {
                var relative = Path.GetRelativePath(stagedOutput, source);
                stagedFiles.Add(Path.GetFullPath(Path.Combine(options.OutputDirectory, relative)));
                var destination = Path.Combine(options.OutputDirectory, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                if (!IsSameFile(source, destination))
                {
                    File.Copy(source, destination, overwrite: true);
                    try { File.SetLastWriteTimeUtc(destination, File.GetLastWriteTimeUtc(source)); } catch { /* best effort */ }
                }
            }
            if (!options.Publish)
            {
                // Remove stale files from older builds without rewriting files whose content is unchanged.
                foreach (var existing in Directory.EnumerateFiles(options.OutputDirectory, "*", SearchOption.AllDirectories).ToList())
                {
                    if (!stagedFiles.Contains(Path.GetFullPath(existing)))
                    {
                        try { File.Delete(existing); } catch { /* best effort */ }
                    }
                }
                foreach (var directory in Directory.EnumerateDirectories(options.OutputDirectory, "*", SearchOption.AllDirectories).OrderByDescending(d => d.Length).ToList())
                {
                    try
                    {
                        if (!Directory.EnumerateFileSystemEntries(directory).Any()) Directory.Delete(directory);
                    }
                    catch { /* best effort */ }
                }
            }
            if (!OperatingSystem.IsWindows())
            {
                var finalHost = HostExecutablePath(options.OutputDirectory, result.AssemblyName);
                if (File.Exists(finalHost))
                {
                    try { File.SetUnixFileMode(finalHost, File.GetUnixFileMode(finalHost) | UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute); }
                    catch { /* best effort */ }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            error.WriteLine($"error {failureCode}: Cannot write output to '{options.OutputDirectory}': {ex.Message}");
            return false;
        }
        finally
        {
            try { if (Directory.Exists(stagedOutput)) Directory.Delete(stagedOutput, recursive: true); } catch { /* best effort */ }
        }
        return true;
    }

    private static bool IsSameFile(string sourcePath, string destinationPath)
    {
        if (!File.Exists(destinationPath)) return false;
        var source = new FileInfo(sourcePath);
        var destination = new FileInfo(destinationPath);
        return source.Length == destination.Length && source.LastWriteTimeUtc == destination.LastWriteTimeUtc;
    }
}
