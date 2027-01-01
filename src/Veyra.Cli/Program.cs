using System.Diagnostics;
using System.Security;
using System.Text;
using Veyra.Core.Configuration;
using Veyra.Core.Diagnostics;
using Veyra.Profiles;

namespace Veyra.Cli;

public static class Program
{
    public const string Version = "1.2.0";

    private static readonly HashSet<string> ValueOptions = new(StringComparer.Ordinal)
    {
        "--profile", "--project", "-o", "--output", "--extends", "--file", "--folder", "--runtime", "--port", "--take",
    };

    public static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        try
        {
            return Run(args, Console.Out, Console.Error);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"error VEY5000: Internal error: {ex.Message}");
            return 1;
        }
    }

    public static int Run(string[] args, TextWriter output, TextWriter error)
    {
        if (args.Length == 0)
        {
            PrintHelp(output);
            return 0;
        }
        var command = args[0];
        if (command is "--help" or "-h" or "help")
        {
            if (command == "help" && args.Length > 1) PrintCommandHelp(args[1], output);
            else PrintHelp(output);
            return 0;
        }
        if (command is "--version" or "-v" or "version")
        {
            output.WriteLine($"veyra {Version}");
            return 0;
        }
        var rest = args[1..];
        return command switch
        {
            "new" => CommandNew(rest, output, error),
            "init" => CommandInit(rest, output, error),
            "run" => CommandRun(rest, output, error),
            "build" => CommandBuild(rest, output, error),
            "check" => CommandCheck(rest, output, error),
            "clean" => CommandClean(rest, output, error),
            "transpile" => CommandTranspile(rest, output, error),
            "format" => CommandFormat(rest, output, error),
            "add" => CommandAdd(rest, output, error),
            "remove" => CommandRemove(rest, output, error),
            "restore" => CommandRestore(rest, output, error),
            "update" => CommandUpdate(rest, output, error),
            "search" => CommandSearch(rest, output, error),
            "publish" => CommandPublish(rest, output, error),
            "serve" => CommandServe(rest, output, error),
            "setup" => CommandSetup(rest, output, error),
            "profile" => CommandProfile(rest, output, error),
            "dotnet" => CommandDotNet(rest, output, error),
            "lsp" => CommandLsp(rest, output, error),
            _ => UnknownCommand(command, output, error),
        };
    }

    private static int UnknownCommand(string command, TextWriter output, TextWriter error)
    {
        error.WriteLine($"error VEY5001: Unknown command '{command}'.");
        error.WriteLine("Run 'veyra --help' to see the available commands.");
        return 2;
    }

    // ---------------------------------------------------------------- argument parsing

    private sealed class ParsedArgs
    {
        public List<string> Positional { get; } = new();
        public Dictionary<string, string?> Options { get; } = new(StringComparer.Ordinal);
        public List<string> Forward { get; } = new();
        public List<string> Errors { get; } = new();

        public bool Has(string name) => Options.ContainsKey(name);
        public string? Get(string name) => Options.TryGetValue(name, out var value) ? value : null;
    }

    private static ParsedArgs ParseArgs(string[] args)
    {
        var result = new ParsedArgs();
        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (arg == "--")
            {
                for (var j = i + 1; j < args.Length; j++) result.Forward.Add(args[j]);
                break;
            }
            if (arg.StartsWith("--", StringComparison.Ordinal) && arg.Contains('='))
            {
                var index = arg.IndexOf('=');
                result.Options[arg[..index]] = arg[(index + 1)..];
                continue;
            }
            if (arg.StartsWith("-", StringComparison.Ordinal) && arg.Length > 1)
            {
                if (ValueOptions.Contains(arg))
                {
                    if (i + 1 >= args.Length)
                    {
                        result.Options[arg] = null;
                        result.Errors.Add($"Option '{arg}' requires a value.");
                    }
                    else
                    {
                        result.Options[arg] = args[++i];
                    }
                }
                else
                {
                    result.Options[arg] = null;
                }
                continue;
            }
            result.Positional.Add(arg);
        }
        return result;
    }

    private static string? ProjectOption(ParsedArgs parsed) => parsed.Get("--project");

    private static int? ValidateArgs(ParsedArgs parsed, TextWriter error, string command, params string[] allowedOptions)
    {
        if (parsed.Errors.Count > 0)
        {
            foreach (var message in parsed.Errors)
                error.WriteLine($"error VEY5002: {message}");
            error.WriteLine($"Run 'veyra help {command}' to see the correct usage.");
            return 2;
        }
        foreach (var option in parsed.Options.Keys)
        {
            if (allowedOptions.Contains(option, StringComparer.Ordinal)) continue;
            error.WriteLine($"error VEY5003: Unknown option '{option}' for '{command}'. Run 'veyra help {command}' to see valid options.");
            return 2;
        }
        return null;
    }

    private static void PrintDiagnostics(DiagnosticBag diagnostics, TextWriter error)
    {
        foreach (var diagnostic in diagnostics.Items)
            error.WriteLine(diagnostic.Format());
    }

    // ---------------------------------------------------------------- project commands

    private static int CommandNew(string[] args, TextWriter output, TextWriter error)
    {
        var parsed = ParseArgs(args);
        if (ValidateArgs(parsed, error, "new", "--profile") is { } usage) return usage;
        if (parsed.Positional.Count == 0)
        {
            error.WriteLine("error VEY5110: Missing project name. Usage: veyra new <name> [--profile <profile>]");
            return 2;
        }
        return ProjectSetup.NewProject(parsed.Positional[0], parsed.Get("--profile"), output, error);
    }

    private static int CommandInit(string[] args, TextWriter output, TextWriter error)
    {
        var parsed = ParseArgs(args);
        if (ValidateArgs(parsed, error, "init", "--profile") is { } usage) return usage;
        return ProjectSetup.InitProject(parsed.Get("--profile"), output, error);
    }

    private static string? FirstFile(ParsedArgs parsed)
    {
        var candidate = parsed.Positional.FirstOrDefault();
        if (candidate is null) return null;
        return candidate.EndsWith(".vey", StringComparison.OrdinalIgnoreCase) || File.Exists(candidate) ? candidate : null;
    }

    private static PipelineResult CompileWithDiagnostics(PipelineOptions options, TextWriter error, int exitCodeOnError = 1)
    {
        var result = CompilerPipeline.Compile(options);
        PrintDiagnostics(result.Diagnostics, error);
        return result;
    }

    private static int CommandRun(string[] args, TextWriter output, TextWriter error)
    {
        var parsed = ParseArgs(args);
        if (ValidateArgs(parsed, error, "run", "--project", "--profile", "--verbose") is { } usage) return usage;
        var file = FirstFile(parsed);
        var projectOption = ProjectOption(parsed);
        string? outputDirectory = null;
        if (file is not null)
        {
            var directory = Path.GetDirectoryName(Path.GetFullPath(file))!;
            if (CompilerPipeline.FindProjectRoot(directory) is null)
                outputDirectory = Path.Combine(DotNetManager.VeyraHome, "cache", "run");
        }
        var result = CompileWithDiagnostics(new PipelineOptions
        {
            SourceFile = file,
            ProjectDirectory = projectOption,
            ProfileOverride = parsed.Get("--profile"),
            OutputDirectory = outputDirectory,
        }, error);
        if (!result.Success)
        {
            error.WriteLine("error VEYR001: Build failed; the program was not run.");
            return 1;
        }
        if (parsed.Has("--verbose")) PrintCompileSummary(result, output);
        var host = DotNetManager.ResolveDotNetHost(result.ProjectDirectory);
        var startInfo = new ProcessStartInfo(host)
        {
            UseShellExecute = false,
            WorkingDirectory = Environment.CurrentDirectory,
        };
        startInfo.ArgumentList.Add(result.OutputAssemblyPath!);
        foreach (var arg in parsed.Forward) startInfo.ArgumentList.Add(arg);
        try
        {
            using var process = Process.Start(startInfo);
            if (process is null)
            {
                error.WriteLine($"error VEYR002: Cannot start '{host}'.");
                return 1;
            }
            process.WaitForExit();
            return process.ExitCode;
        }
        catch (Exception ex)
        {
            error.WriteLine($"error VEYR002: Cannot run the program: {ex.Message}");
            return 1;
        }
    }

    private static int CommandBuild(string[] args, TextWriter output, TextWriter error)
    {
        var parsed = ParseArgs(args);
        if (ValidateArgs(parsed, error, "build", "--release", "--verbose", "--project", "--profile", "-o", "--output") is { } usage) return usage;
        var file = FirstFile(parsed);
        var verbose = parsed.Has("--verbose");
        var release = parsed.Has("--release");
        var configuration = release ? "Release" : "Debug";
        if (file is not null && CompilerPipeline.FindProjectRoot(Path.GetDirectoryName(Path.GetFullPath(file))!) is null)
        {
            // Standalone file build: use the in-process Roslyn path.
            var single = CompileWithDiagnostics(new PipelineOptions
            {
                SourceFile = file,
                ProjectDirectory = ProjectOption(parsed),
                ProfileOverride = parsed.Get("--profile"),
                ConfigurationOverride = release ? "Release" : null,
            }, error);
            if (!single.Success) return 1;
            output.WriteLine($"Built {single.AssemblyName} -> {single.OutputAssemblyPath}");
            return 0;
        }
        var result = CompileWithDiagnostics(new PipelineOptions
        {
            SourceFile = null,
            ProjectDirectory = ProjectOption(parsed),
            ProfileOverride = parsed.Get("--profile"),
            TranspileOnly = true,
            ConfigurationOverride = configuration,
        }, error);
        if (!result.Success)
        {
            DeleteBuildConfigurationOutput(ProjectOption(parsed), configuration);
            return 1;
        }
        if (result.Manifest is null || result.Manifest.IsLibrary)
        {
            error.WriteLine("error VEY5302: The project is not an executable application.");
            return 1;
        }
        var projectDirectory = result.ProjectDirectory ?? Directory.GetCurrentDirectory();
        var outputOption = parsed.Get("-o") ?? parsed.Get("--output");
        var finalOutput = Path.GetFullPath(outputOption ?? Path.Combine(projectDirectory, "build", configuration.ToLowerInvariant()));
        var staging = Path.Combine(projectDirectory, "obj", "sdk", result.AssemblyName, configuration.ToLowerInvariant());
        var options = new SdkBuildOptions
        {
            Configuration = configuration,
            OutputDirectory = finalOutput,
            StagingDirectory = staging,
        };
        if (!SdkBuild.Execute(result, result.Manifest, options, output, error, out _))
        {
            DeleteBuildConfigurationOutput(ProjectOption(parsed), configuration, result.ProjectDirectory);
            return 1;
        }
        if (verbose) PrintCompileSummary(result, output);
        var hostPath = SdkBuild.HostExecutablePath(finalOutput, result.AssemblyName);
        output.WriteLine($"Built {result.AssemblyName} ({configuration}) -> {hostPath}");
        if (result.Assets.Count > 0) output.WriteLine($"Included {result.Assets.Count} asset file(s).");
        return 0;
    }

    private static void DeleteBuildConfigurationOutput(string? projectOption, string configuration, string? knownProjectDirectory = null)
    {
        var root = knownProjectDirectory
            ?? (projectOption is { } option ? Path.GetFullPath(option) : CompilerPipeline.FindProjectRoot(Directory.GetCurrentDirectory()));
        if (root is null) return;
        var directory = Path.Combine(root, "build", configuration.ToLowerInvariant());
        try { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); } catch { /* best effort */ }
    }

    private static void PrintCompileSummary(PipelineResult result, TextWriter output)
    {
        output.WriteLine($"Building {result.AssemblyName}...");
        output.WriteLine($"{result.SourceFiles.Count} files checked");
        if (result.FromCache) output.WriteLine("Compilation reused from cache");
        if (result.ChangedFiles > 0) output.WriteLine($"{result.ChangedFiles} file(s) changed");
        if (result.ReusedFiles > 0) output.WriteLine($"{result.ReusedFiles} file(s) reused from cache");
    }

    private static int CommandCheck(string[] args, TextWriter output, TextWriter error)
    {
        var parsed = ParseArgs(args);
        if (ValidateArgs(parsed, error, "check", "--project", "--profile", "--verbose") is { } usage) return usage;
        var file = FirstFile(parsed);
        var result = CompileWithDiagnostics(new PipelineOptions
        {
            SourceFile = file,
            ProjectDirectory = ProjectOption(parsed),
            ProfileOverride = parsed.Get("--profile"),
            CheckOnly = true,
        }, error);
        if (!result.Success) return 1;
        if (parsed.Has("--verbose")) PrintCompileSummary(result, output);
        output.WriteLine($"Check passed: {result.SourceFiles.Count} file(s), no errors.");
        return 0;
    }

    private static int CommandClean(string[] args, TextWriter output, TextWriter error)
    {
        var parsed = ParseArgs(args);
        if (ValidateArgs(parsed, error, "clean", "--project") is { } usage) return usage;
        var root = parsed.Get("--project") is { } explicitDir ? Path.GetFullPath(explicitDir) : CompilerPipeline.FindProjectRoot(Directory.GetCurrentDirectory());
        if (root is null)
        {
            error.WriteLine("error VEY5120: No veyra.toml found. Run 'veyra clean' inside a project.");
            return 1;
        }
        var removed = 0;
        foreach (var name in new[] { "build", "obj" })
        {
            var directory = Path.Combine(root, name);
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
                removed++;
            }
        }
        output.WriteLine(removed > 0 ? $"Cleaned build outputs in {root}." : $"Nothing to clean in {root}.");
        return 0;
    }

    private static int CommandTranspile(string[] args, TextWriter output, TextWriter error)
    {
        var parsed = ParseArgs(args);
        if (ValidateArgs(parsed, error, "transpile", "--project", "--profile", "-o", "--output") is { } usage) return usage;
        var file = FirstFile(parsed);
        var result = CompileWithDiagnostics(new PipelineOptions
        {
            SourceFile = file,
            ProjectDirectory = ProjectOption(parsed),
            ProfileOverride = parsed.Get("--profile"),
            TranspileOnly = true,
        }, error);
        if (!result.Success) return 1;
        var target = parsed.Get("-o") ?? parsed.Get("--output");
        if (string.IsNullOrWhiteSpace(target))
        {
            output.Write(result.GeneratedSource);
            return 0;
        }
        var full = Path.GetFullPath(target!);
        if (full.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, result.GeneratedSource);
            output.WriteLine($"Wrote generated C# to {full}");
        }
        else
        {
            Directory.CreateDirectory(full);
            var path = Path.Combine(full, result.AssemblyName + ".cs");
            File.WriteAllText(path, result.GeneratedSource);
            output.WriteLine($"Wrote generated C# to {path}");
        }
        return 0;
    }

    // ---------------------------------------------------------------- format

    private static int CommandFormat(string[] args, TextWriter output, TextWriter error)
    {
        var parsed = ParseArgs(args);
        if (ValidateArgs(parsed, error, "format", "--check") is { } usage) return usage;
        var check = parsed.Has("--check");
        var files = new List<string>();
        foreach (var path in parsed.Positional)
        {
            var full = Path.GetFullPath(path);
            if (Directory.Exists(full))
                files.AddRange(Directory.EnumerateFiles(full, "*.vey", SearchOption.AllDirectories));
            else if (File.Exists(full))
                files.Add(full);
            else
            {
                error.WriteLine($"error VEY5130: File or directory '{path}' was not found.");
                return 1;
            }
        }
        if (files.Count == 0)
        {
            var root = CompilerPipeline.FindProjectRoot(Directory.GetCurrentDirectory());
            if (root is not null)
            {
                var bag = new DiagnosticBag();
                var manifest = VeyraManifest.Load(Path.Combine(root, VeyraManifest.FileName), bag);
                if (manifest is null)
                {
                    PrintDiagnostics(bag, error);
                    return 1;
                }
                var sourceDirectories = manifest.Sources.Count > 0 ? manifest.Sources : new List<string> { "." };
                foreach (var relative in sourceDirectories)
                {
                    var directory = Path.GetFullPath(Path.Combine(root, relative));
                    if (Directory.Exists(directory))
                        files.AddRange(Directory.EnumerateFiles(directory, "*.vey", SearchOption.AllDirectories));
                }
            }
            else
            {
                files.AddRange(Directory.EnumerateFiles(Directory.GetCurrentDirectory(), "*.vey", SearchOption.TopDirectoryOnly));
            }
        }
        files = files.Select(Path.GetFullPath).Distinct(StringComparer.Ordinal).OrderBy(f => f, StringComparer.Ordinal).ToList();
        if (files.Count == 0)
        {
            error.WriteLine("error VEY5131: No .vey files to format.");
            return 1;
        }

        var unformatted = 0;
        var formatted = 0;
        foreach (var file in files)
        {
            var directory = Path.GetDirectoryName(file)!;
            var root = CompilerPipeline.FindProjectRoot(directory);
            var bag = new DiagnosticBag();
            string profileName = BuiltInProfiles.DefaultName;
            if (root is not null)
            {
                var manifest = VeyraManifest.Load(Path.Combine(root, VeyraManifest.FileName), bag);
                if (manifest is null)
                {
                    PrintDiagnostics(bag, error);
                    return 1;
                }
                profileName = manifest.Profile;
            }
            var registry = new ProfileRegistry(root);
            var profile = registry.Resolve(profileName, bag);
            if (profile is null)
            {
                PrintDiagnostics(bag, error);
                return 1;
            }
            var original = File.ReadAllText(file);
            var updated = new VeyraFormatter(profile).Format(original);
            if (updated == original)
            {
                if (!check) { /* already formatted */ }
                continue;
            }
            if (check)
            {
                unformatted++;
                output.WriteLine($"would reformat {file}");
            }
            else
            {
                File.WriteAllText(file, updated);
                formatted++;
                output.WriteLine($"formatted {file}");
            }
        }
        if (check)
        {
            if (unformatted > 0)
            {
                error.WriteLine($"error VEY5132: {unformatted} file(s) are not formatted. Run 'veyra format' to fix them.");
                return 1;
            }
            output.WriteLine($"All {files.Count} file(s) are formatted.");
            return 0;
        }
        output.WriteLine(formatted == 0 ? $"All {files.Count} file(s) already formatted." : $"Formatted {formatted} of {files.Count} file(s).");
        return 0;
    }

    // ---------------------------------------------------------------- packages

    private static (string Directory, VeyraManifest Manifest)? RequireProject(TextWriter error, string? projectOption = null)
    {
        var root = projectOption is not null ? Path.GetFullPath(projectOption) : CompilerPipeline.FindProjectRoot(Directory.GetCurrentDirectory());
        if (root is null)
        {
            error.WriteLine("error VEY5400: No veyra.toml found. Run this command inside a Veyra project.");
            return null;
        }
        var bag = new DiagnosticBag();
        var manifest = VeyraManifest.Load(Path.Combine(root, VeyraManifest.FileName), bag);
        if (manifest is null)
        {
            PrintDiagnostics(bag, error);
            return null;
        }
        return (root, manifest);
    }

    private static void SaveManifest(string directory, VeyraManifest manifest) =>
        File.WriteAllText(Path.Combine(directory, VeyraManifest.FileName), manifest.ToToml());

    private static int CommandAdd(string[] args, TextWriter output, TextWriter error)
    {
        var parsed = ParseArgs(args);
        if (ValidateArgs(parsed, error, "add", "--project") is { } usage) return usage;
        if (parsed.Positional.Count == 0)
        {
            error.WriteLine("error VEY5410: Missing package name. Usage: veyra add <Package>[@<version>]");
            return 2;
        }
        var spec = parsed.Positional[0];
        var name = spec;
        var version = "*";
        var at = spec.LastIndexOf('@');
        if (at > 0)
        {
            name = spec[..at];
            version = spec[(at + 1)..];
        }
        if (string.IsNullOrWhiteSpace(name))
        {
            error.WriteLine($"error VEY5411: Invalid package specification '{spec}'.");
            return 1;
        }
        if (RequireProject(error, ProjectOption(parsed)) is not { } project) return 1;
        (var directory, var manifest) = project;
        manifest.Dependencies[name] = version;
        var bag = new DiagnosticBag();
        SaveManifest(directory, manifest);
        PackageManager.Restore(directory, manifest, bag, update: false);
        PrintDiagnostics(bag, error);
        if (bag.HasErrors)
        {
            manifest.Dependencies.Remove(name);
            SaveManifest(directory, manifest);
            error.WriteLine($"error VEY5412: Package '{name}' was not added.");
            return 1;
        }
        var lockFile = PackageManager.LoadLock(directory);
        var resolved = lockFile is not null && lockFile.Packages.TryGetValue(name, out var entry) ? entry.Version : version;
        output.WriteLine($"Added {name} {resolved} to {VeyraManifest.FileName}");
        return 0;
    }

    private static int CommandRemove(string[] args, TextWriter output, TextWriter error)
    {
        var parsed = ParseArgs(args);
        if (ValidateArgs(parsed, error, "remove", "--project") is { } usage) return usage;
        if (parsed.Positional.Count == 0)
        {
            error.WriteLine("error VEY5420: Missing package name. Usage: veyra remove <Package>");
            return 2;
        }
        var name = parsed.Positional[0];
        if (RequireProject(error, ProjectOption(parsed)) is not { } project) return 1;
        (var directory, var manifest) = project;
        var existingKey = manifest.Dependencies.Keys.FirstOrDefault(k => k.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (existingKey is null)
        {
            error.WriteLine($"error VEY5421: Package '{name}' is not a dependency in {VeyraManifest.FileName}.");
            return 1;
        }
        manifest.Dependencies.Remove(existingKey);
        SaveManifest(directory, manifest);
        var packageDirectory = Path.Combine(directory, PackageManager.PackagesDirectoryName, existingKey.ToLowerInvariant());
        if (Directory.Exists(packageDirectory)) Directory.Delete(packageDirectory, recursive: true);
        var bag = new DiagnosticBag();
        if (manifest.Dependencies.Count > 0) PackageManager.Restore(directory, manifest, bag, update: false);
        else PackageManager.SaveLock(directory, new PackageLock());
        PrintDiagnostics(bag, error);
        if (bag.HasErrors) return 1;
        output.WriteLine($"Removed {existingKey} from {VeyraManifest.FileName}");
        return 0;
    }

    private static int CommandRestore(string[] args, TextWriter output, TextWriter error)
    {
        var parsed = ParseArgs(args);
        if (ValidateArgs(parsed, error, "restore", "--project") is { } usage) return usage;
        if (RequireProject(error, ProjectOption(parsed)) is not { } project) return 1;
        (var directory, var manifest) = project;
        if (manifest.Dependencies.Count == 0)
        {
            output.WriteLine("No dependencies to restore.");
            return 0;
        }
        var bag = new DiagnosticBag();
        PackageManager.Restore(directory, manifest, bag, update: false);
        PrintDiagnostics(bag, error);
        if (bag.HasErrors) return 1;
        var lockFile = PackageManager.LoadLock(directory);
        output.WriteLine($"Restored {lockFile?.Packages.Count ?? 0} package(s).");
        return 0;
    }

    private static int CommandUpdate(string[] args, TextWriter output, TextWriter error)
    {
        var parsed = ParseArgs(args);
        if (ValidateArgs(parsed, error, "update", "--project") is { } usage) return usage;
        if (RequireProject(error, ProjectOption(parsed)) is not { } project) return 1;
        (var directory, var manifest) = project;
        if (manifest.Dependencies.Count == 0)
        {
            output.WriteLine("No dependencies to update.");
            return 0;
        }
        var bag = new DiagnosticBag();
        if (parsed.Positional.Count > 0)
        {
            var name = parsed.Positional[0];
            var key = manifest.Dependencies.Keys.FirstOrDefault(k => k.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (key is null)
            {
                error.WriteLine($"error VEY5430: Package '{name}' is not a dependency in {VeyraManifest.FileName}.");
                return 1;
            }
            var lockFile = PackageManager.LoadLock(directory) ?? new PackageLock();
            lockFile.Packages.Remove(key);
            PackageManager.SaveLock(directory, lockFile);
            PackageManager.Restore(directory, manifest, bag, update: false);
            PrintDiagnostics(bag, error);
            if (bag.HasErrors) return 1;
            var updatedLock = PackageManager.LoadLock(directory);
            var resolved = updatedLock is not null && updatedLock.Packages.TryGetValue(key, out var entry) ? entry.Version : "?";
            output.WriteLine($"Updated {key} to {resolved}");
            return 0;
        }
        PackageManager.Restore(directory, manifest, bag, update: true);
        PrintDiagnostics(bag, error);
        if (bag.HasErrors) return 1;
        var lockAfter = PackageManager.LoadLock(directory);
        output.WriteLine($"Updated {lockAfter?.Packages.Count ?? 0} package(s).");
        return 0;
    }

    private static int CommandSearch(string[] args, TextWriter output, TextWriter error)
    {
        var parsed = ParseArgs(args);
        if (ValidateArgs(parsed, error, "search", "--take") is { } usage) return usage;
        if (parsed.Positional.Count == 0)
        {
            error.WriteLine("error VEY5435: Missing search query. Usage: veyra search <query> [--take <n>]");
            return 2;
        }
        var query = string.Join(" ", parsed.Positional);
        var take = 10;
        if (parsed.Has("--take"))
        {
            var raw = parsed.Get("--take");
            if (!int.TryParse(raw, out take) || take < 1 || take > 50)
            {
                error.WriteLine($"error VEY5436: Invalid --take value '{raw}'. Use an integer from 1 to 50.");
                return 2;
            }
        }
        var results = PackageSearch.Search(query, take, out var searchError);
        if (searchError is not null)
        {
            error.WriteLine($"error VEY5437: Package search failed: {searchError}");
            return 1;
        }
        if (results.Count == 0)
        {
            output.WriteLine($"No NuGet packages matched '{query}'.");
            return 0;
        }
        output.WriteLine($"NuGet packages matching '{query}' ({results.Count}):");
        foreach (var result in results)
        {
            output.WriteLine();
            output.WriteLine($"{result.Id} {result.Version}");
            if (!string.IsNullOrWhiteSpace(result.Description))
            {
                var description = result.Description.Replace('\r', ' ').Replace('\n', ' ').Trim();
                output.WriteLine(description.Length > 160 ? "  " + description[..157] + "..." : "  " + description);
            }
            output.WriteLine($"  https://www.nuget.org/packages/{result.Id}/{result.Version}");
        }
        output.WriteLine();
        output.WriteLine("Add a package with: veyra add <Package>[@<version>]");
        return 0;
    }

    // ---------------------------------------------------------------- publish

    private static int CommandPublish(string[] args, TextWriter output, TextWriter error)
    {
        var parsed = ParseArgs(args);
        if (ValidateArgs(parsed, error, "publish", "--project", "--runtime", "--self-contained", "--framework-dependent", "--single-file", "--aot", "--verbose", "-o", "--output") is { } usage) return usage;
        if (RequireProject(error, ProjectOption(parsed)) is not { } project) return 1;
        (var directory, var manifest) = project;
        if (manifest.IsLibrary)
        {
            error.WriteLine("error VEY5440: Projects with build.target = \"library\" cannot be published as an application.");
            return 1;
        }
        var requestedRuntime = parsed.Get("--runtime");
        if (parsed.Has("--runtime") && string.IsNullOrWhiteSpace(requestedRuntime))
        {
            error.WriteLine("error VEY5442: Option '--runtime' requires a runtime identifier or 'all'.");
            return 2;
        }
        if (requestedRuntime is not null && !PublishService.IsAll(requestedRuntime) && !SdkBuild.IsSupportedRuntime(requestedRuntime) && !BrowserPublishService.IsBrowserWasm(requestedRuntime))
        {
            error.WriteLine($"error VEY5442: Unsupported runtime identifier '{requestedRuntime}'. Supported: {string.Join(", ", SdkBuild.SupportedRuntimes)}, browser-wasm, or 'all'.");
            return 1;
        }
        var verbose = parsed.Has("--verbose");
        var singleFile = parsed.Has("--single-file");
        var aot = parsed.Has("--aot");
        var configuredRuntime = requestedRuntime ?? manifest.PublishRuntime;
        if (!string.IsNullOrWhiteSpace(configuredRuntime)) configuredRuntime = configuredRuntime!.Trim().ToLowerInvariant();
        var allRuntimes = PublishService.IsAll(configuredRuntime);
        if (configuredRuntime is not null && !allRuntimes && !SdkBuild.IsSupportedRuntime(configuredRuntime) && !BrowserPublishService.IsBrowserWasm(configuredRuntime))
        {
            error.WriteLine($"error VEY5442: Unsupported runtime identifier '{configuredRuntime}' from [publish] runtime. Supported: {string.Join(", ", SdkBuild.SupportedRuntimes)}, browser-wasm, or 'all'.");
            return 1;
        }
        var selfContainedValue = parsed.Get("--self-contained");
        var explicitSelfContained = parsed.Has("--self-contained") &&
            (selfContainedValue is null || selfContainedValue.Equals("true", StringComparison.OrdinalIgnoreCase));
        var explicitFrameworkDependent = parsed.Has("--framework-dependent") ||
            (parsed.Has("--self-contained") && string.Equals(selfContainedValue, "false", StringComparison.OrdinalIgnoreCase));
        if (parsed.Has("--self-contained") && selfContainedValue is not null &&
            !selfContainedValue.Equals("true", StringComparison.OrdinalIgnoreCase) && !selfContainedValue.Equals("false", StringComparison.OrdinalIgnoreCase))
        {
            error.WriteLine("error VEY5443: --self-contained expects 'true' or 'false'.");
            return 2;
        }
        if (explicitSelfContained && explicitFrameworkDependent)
        {
            error.WriteLine("error VEY5443: --self-contained and --framework-dependent cannot be combined.");
            return 1;
        }
        var runtime = configuredRuntime;
        var browserWasm = BrowserPublishService.IsBrowserWasm(runtime);
        if (browserWasm && (singleFile || aot))
        {
            error.WriteLine("error VEY5443: --single-file and --aot are not supported for browser-wasm; the browser target always produces framework runtime artifacts plus app files.");
            return 1;
        }
        if (runtime is null && (singleFile || aot))
            runtime = SdkBuild.CurrentHostRuntime();
        var selfContained = explicitSelfContained
            ? true
            : explicitFrameworkDependent
                ? false
                : runtime is not null || allRuntimes || manifest.PublishSelfContained;
        if (runtime is null && !allRuntimes && selfContained)
            runtime = SdkBuild.CurrentHostRuntime();
        if (aot)
        {
            if (explicitFrameworkDependent)
            {
                error.WriteLine("error VEY5443: Native AOT requires a self-contained publish and cannot be combined with --framework-dependent.");
                return 1;
            }
            selfContained = true;
        }

        var result = CompileWithDiagnostics(new PipelineOptions
        {
            ProjectDirectory = directory,
            TranspileOnly = true,
            ConfigurationOverride = "Release",
        }, error);
        if (!result.Success) return 1;
        if (verbose) PrintCompileSummary(result, output);
        if (result.Assets.Count > 0) output.WriteLine($"Including {result.Assets.Count} asset file(s).");

        var publishDirectory = parsed.Get("-o") ?? parsed.Get("--output");
        if (browserWasm)
        {
            var browserDiagnostics = new DiagnosticBag();
            BrowserPublishService.Validate(result, directory, browserDiagnostics);
            PrintDiagnostics(browserDiagnostics, error);
            if (browserDiagnostics.HasErrors) return 1;
            var browserOutput = Path.GetFullPath(publishDirectory ?? Path.Combine(directory, "publish", "browser-wasm"));
            var browserStaging = Path.Combine(directory, "obj", "publish", result.AssemblyName, "Release", "browser-wasm");
            output.WriteLine($"Publishing {result.AssemblyName} for browser-wasm...");
            if (!BrowserPublishService.Publish(result, manifest, directory, browserStaging, browserOutput, output, error, out _)) return 1;
            return 0;
        }

        var mode = (selfContained ? "self-contained" : "framework-dependent") + (singleFile ? ", single-file" : "") + (aot ? ", Native AOT" : "");

        bool PublishOne(string? targetRuntime, string outputDirectory, bool announce)
        {
            var stagingDirectory = PublishService.StagingDirectory(directory, result.AssemblyName, targetRuntime, singleFile, aot);
            if (Directory.Exists(stagingDirectory)) Directory.Delete(stagingDirectory, recursive: true);
            if (announce) output.WriteLine($"Publishing {result.AssemblyName}...");
            var options = new SdkBuildOptions
            {
                Configuration = "Release",
                OutputDirectory = outputDirectory,
                StagingDirectory = stagingDirectory,
                RuntimeIdentifier = targetRuntime,
                SelfContained = selfContained,
                SingleFile = singleFile,
                Aot = aot,
                Publish = true,
                Optimize = true,
            };
            if (!SdkBuild.Execute(result, manifest, options, output, error, out _)) return false;
            var hostPath = SdkBuild.HostExecutablePath(outputDirectory, result.AssemblyName, targetRuntime);
            output.WriteLine($"Published {result.AssemblyName} ({targetRuntime ?? "portable"}, {mode}) -> {hostPath}");
            return true;
        }

        if (allRuntimes)
        {
            var outputRoot = Path.GetFullPath(publishDirectory ?? Path.Combine(directory, "publish"));
            output.WriteLine($"Publishing {result.AssemblyName} for {PublishService.AllRuntimes.Length} runtime(s)...");
            return PublishService.RunBatch(PublishService.AllRuntimes, targetRuntime =>
            {
                var targetOutput = Path.Combine(outputRoot, targetRuntime);
                var success = PublishOne(targetRuntime, targetOutput, announce: false);
                return new PublishAttempt(targetRuntime, success, success ? SdkBuild.HostExecutablePath(targetOutput, result.AssemblyName, targetRuntime) : null);
            }, output);
        }

        var defaultOutput = runtime is null ? Path.Combine(directory, "publish") : Path.Combine(directory, "publish", runtime);
        var outputDirectory = Path.GetFullPath(publishDirectory ?? defaultOutput);
        if (!PublishOne(runtime, outputDirectory, announce: true)) return 1;
        return 0;
    }

    // ---------------------------------------------------------------- serve

    private static int CommandServe(string[] args, TextWriter output, TextWriter error)
    {
        var parsed = ParseArgs(args);
        if (ValidateArgs(parsed, error, "serve", "--project", "--port", "--output", "-o") is { } usage) return usage;
        if (parsed.Positional.Count > 0)
        {
            error.WriteLine($"error VEY5400: Unexpected argument '{parsed.Positional[0]}'. Usage: veyra serve [--port <port>] [--output <dir>] [--project <dir>]");
            return 2;
        }
        if (RequireProject(error, ProjectOption(parsed)) is not { } project) return 1;
        (var directory, _) = project;
        var port = 8080;
        if (parsed.Has("--port"))
        {
            var rawPort = parsed.Get("--port");
            if (!int.TryParse(rawPort, out port) || port < 1 || port > 65535)
            {
                error.WriteLine($"error VEY5453: Invalid port '{rawPort}'. Port must be an integer from 1 to 65535.");
                return 2;
            }
        }
        var outputDirectory = Path.GetFullPath(parsed.Get("--output") ?? parsed.Get("-o") ?? Path.Combine(directory, "publish", "browser-wasm"));
        if (!Directory.Exists(outputDirectory) || !File.Exists(Path.Combine(outputDirectory, "index.html")))
        {
            error.WriteLine($"error VEY5452: Browser output not found at '{outputDirectory}'.");
            error.WriteLine("Run 'veyra publish --runtime browser-wasm' first, or pass --output <dir> to serve another folder.");
            return 1;
        }
        using var server = new StaticFileServer(outputDirectory, port);
        try
        {
            server.Start();
        }
        catch (System.Net.Sockets.SocketException ex)
        {
            error.WriteLine($"error VEY5453: Cannot bind http://127.0.0.1:{port}/ ({ex.Message}). Use --port <port> to choose another port.");
            return 1;
        }
        output.WriteLine($"Serving {outputDirectory} at {server.Url}");
        output.WriteLine("Loopback only. Press Ctrl+C to stop.");
        output.Flush();
        using var cancellation = new CancellationTokenSource();
        ConsoleCancelEventHandler handler = (_, eventArgs) =>
        {
            eventArgs.Cancel = true;
            cancellation.Cancel();
        };
        Console.CancelKeyPress += handler;
        try
        {
            server.RunAsync(cancellation.Token).GetAwaiter().GetResult();
        }
        finally
        {
            Console.CancelKeyPress -= handler;
        }
        output.WriteLine("Stopped.");
        return 0;
    }

    // ---------------------------------------------------------------- setup

    private static int CommandSetup(string[] args, TextWriter output, TextWriter error)
    {
        if (args.Length == 0)
        {
            error.WriteLine("error VEY5140: Missing editor. Usage: veyra setup vscode | veyra setup zed");
            return 2;
        }
        var parsed = ParseArgs(args);
        if (ValidateArgs(parsed, error, "setup") is { } usage) return usage;
        if (parsed.Positional.Count == 0)
        {
            error.WriteLine("error VEY5140: Missing editor. Usage: veyra setup vscode | veyra setup zed");
            return 2;
        }
        return ProjectSetup.SetupEditor(parsed.Positional[0], output, error);
    }

    // ---------------------------------------------------------------- profiles

    private static int CommandProfile(string[] args, TextWriter output, TextWriter error)
    {
        if (args.Length == 0)
        {
            error.WriteLine("error VEY4300: Missing profile subcommand. Use list, install, create or use.");
            return 2;
        }
        var sub = args[0];
        var rest = args[1..];
        var parsed = ParseArgs(rest);
        if (ValidateArgs(parsed, error, "profile", "--project", "--extends") is { } usage) return usage;
        switch (sub)
        {
            case "list":
            {
                var root = ProjectOption(parsed) is { } explicitDir ? Path.GetFullPath(explicitDir) : CompilerPipeline.FindProjectRoot(Directory.GetCurrentDirectory());
                var registry = new ProfileRegistry(root);
                var invalid = false;
                foreach (var diagnostic in registry.LoadDiagnostics)
                {
                    error.WriteLine(diagnostic.Format());
                    if (diagnostic.Severity == DiagnosticSeverity.Error) invalid = true;
                }
                output.WriteLine($"{"Name",-14} {"Base",-10} {"Style",-8} {"Built-in",-9} Source");
                foreach (var info in registry.ListProfiles())
                {
                    if (info.IsBuiltIn) output.WriteLine($"{info.Name,-14} {info.BaseName,-10} {info.BlockStyle.ToString().ToLowerInvariant(),-8} {"yes",-9} {info.SourcePath ?? "(built in)"}");
                    else output.WriteLine($"{info.Name,-14} {info.BaseName,-10} {info.BlockStyle.ToString().ToLowerInvariant(),-8} {"no",-9} {info.SourcePath ?? "(installed)"}");
                }
                if (invalid) error.WriteLine("error VEY4306: One or more profile files are invalid. Fix the diagnostics above.");
                return invalid ? 1 : 0;
            }
            case "install":
            {
                if (parsed.Positional.Count == 0)
                {
                    error.WriteLine("error VEY4301: Missing profile name or path. Usage: veyra profile install <name|path.langdef>");
                    return 2;
                }
                var argument = parsed.Positional[0];
                var root = CompilerPipeline.FindProjectRoot(Directory.GetCurrentDirectory());
                var targetDirectory = root is not null ? Path.Combine(root, "profiles") : ProfileRegistry.DefaultUserProfileDirectory;
                var registry = new ProfileRegistry(root);
                var bag = new DiagnosticBag();
                if (argument.EndsWith(".langdef", StringComparison.OrdinalIgnoreCase) || File.Exists(argument))
                {
                    var full = Path.GetFullPath(argument);
                    if (!File.Exists(full))
                    {
                        error.WriteLine($"error VEY4302: Profile file '{argument}' was not found.");
                        return 1;
                    }
                    var parsedFile = LangdefParser.ParseFile(full);
                    foreach (var d in parsedFile.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error))
                        bag.Add(d);
                    if (bag.HasErrors)
                    {
                        PrintDiagnostics(bag, error);
                        return 1;
                    }
                    var forbidden = parsedFile.Profiles.FirstOrDefault(p => p.Name.Equals(BuiltInProfiles.DefaultName, StringComparison.OrdinalIgnoreCase));
                    if (forbidden is not null)
                    {
                        error.WriteLine("error VEY4211: The built-in 'Default' profile cannot be installed or overridden.");
                        return 1;
                    }
                    Directory.CreateDirectory(targetDirectory);
                    var destination = Path.Combine(targetDirectory, Path.GetFileName(full));
                    if (!string.Equals(Path.GetFullPath(destination), full, StringComparison.OrdinalIgnoreCase))
                        File.Copy(full, destination, overwrite: true);
                    var names = string.Join(", ", parsedFile.Profiles.Select(p => p.Name));
                    output.WriteLine($"Installed profile ({names}) to {destination}");
                    output.WriteLine("The active profile was not changed. Run 'veyra profile use <name>' to select it.");
                    return 0;
                }
                var installedPath = registry.InstallBuiltIn(argument, targetDirectory, bag);
                if (installedPath is null)
                {
                    PrintDiagnostics(bag, error);
                    return 1;
                }
                output.WriteLine($"Installed built-in profile '{argument}' to {installedPath}");
                output.WriteLine("The active profile was not changed. Run 'veyra profile use <name>' to select it.");
                return 0;
            }
            case "create":
            {
                if (parsed.Positional.Count == 0)
                {
                    error.WriteLine("error VEY4303: Missing profile name. Usage: veyra profile create <name> [--extends <base>]");
                    return 2;
                }
                var name = parsed.Positional[0];
                var baseName = parsed.Get("--extends") ?? BuiltInProfiles.DefaultName;
                var root = CompilerPipeline.FindProjectRoot(Directory.GetCurrentDirectory());
                var targetDirectory = root is not null ? Path.Combine(root, "profiles") : ProfileRegistry.DefaultUserProfileDirectory;
                var registry = new ProfileRegistry(root);
                var bag = new DiagnosticBag();
                var path = registry.CreateProfile(name, targetDirectory, baseName, bag);
                if (path is null)
                {
                    PrintDiagnostics(bag, error);
                    return 1;
                }
                output.WriteLine($"Created profile '{name}' (extends '{baseName}') at {path}");
                output.WriteLine("The active profile was not changed. Run 'veyra profile use <name>' to select it.");
                return 0;
            }
            case "use":
            {
                if (parsed.Positional.Count == 0)
                {
                    error.WriteLine("error VEY4304: Missing profile name. Usage: veyra profile use <name>");
                    return 2;
                }
                if (RequireProject(error, ProjectOption(parsed)) is not { } project) return 1;
                (var directory, var manifest) = project;
                var registry = new ProfileRegistry(directory);
                var bag = new DiagnosticBag();
                var profile = registry.Resolve(parsed.Positional[0], bag);
                if (profile is null)
                {
                    PrintDiagnostics(bag, error);
                    return 1;
                }
                manifest.Profile = profile.Name;
                SaveManifest(directory, manifest);
                output.WriteLine($"Active profile set to '{profile.Name}' in {VeyraManifest.FileName}");
                return 0;
            }
            default:
                error.WriteLine($"error VEY4305: Unknown profile subcommand '{sub}'. Use list, install, create or use.");
                return 2;
        }
    }

    // ---------------------------------------------------------------- dotnet manager

    private static int CommandDotNet(string[] args, TextWriter output, TextWriter error)
    {
        if (args.Length == 0)
        {
            error.WriteLine("error VEY5520: Missing dotnet subcommand. Use install, path, bin, remove, list, info, use or detect.");
            return 2;
        }
        var sub = args[0];
        var parsed = ParseArgs(args[1..]);
        if (ValidateArgs(parsed, error, "dotnet", "--file", "--folder", "--project") is { } usage) return usage;
        switch (sub)
        {
            case "install":
                return DotNetManager.Install(parsed.Positional.FirstOrDefault(), output);
            case "path":
                return DotNetManager.SetManagedRoot(parsed.Positional.FirstOrDefault(), output);
            case "bin":
                return DotNetManager.RegisterBinary(parsed.Get("--file"), parsed.Get("--folder"), output);
            case "remove":
                return DotNetManager.Remove(parsed.Positional.FirstOrDefault(), output);
            case "list":
                return DotNetManager.List(output);
            case "info":
                return DotNetManager.Info(output, ProjectOption(parsed));
            case "use":
                return DotNetManager.Use(parsed.Positional.FirstOrDefault(), output, ProjectOption(parsed));
            case "detect":
                return DotNetManager.Detect(output);
            default:
                error.WriteLine($"error VEY5521: Unknown dotnet subcommand '{sub}'. Use install, path, bin, remove, list, info, use or detect.");
                return 2;
        }
    }

    // ---------------------------------------------------------------- language server

    public static int CommandLsp(string[] args, TextWriter output, TextWriter error)
    {
        foreach (var arg in args)
        {
            if (arg is "--help" or "-h" or "help")
            {
                output.WriteLine("Usage: veyra lsp [--stdio]");
                output.WriteLine("Runs the Veyra language server over stdin/stdout using the Language Server Protocol.");
                output.WriteLine("Protocol messages are written to stdout only; logs and diagnostics go to stderr.");
                return 0;
            }
            if (arg is "--version" or "-V")
            {
                output.WriteLine($"Veyra Language Server {Version}");
                return 0;
            }
        }
        foreach (var arg in args)
        {
            if (arg != "--stdio")
            {
                error.WriteLine($"error VEY5011: Unknown lsp option '{arg}'. Usage: veyra lsp [--stdio]");
                return 2;
            }
        }
        try
        {
            var server = new Veyra.LanguageServer.LspServer(Console.OpenStandardInput(), Console.OpenStandardOutput(), error);
            return server.RunAsync().GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            error.WriteLine($"error VEY5010: Language server failed to start: {ex.Message}");
            return 1;
        }
    }

    // ---------------------------------------------------------------- help

    private static void PrintCommandHelp(string command, TextWriter output)
    {
        var text = command switch
        {
            "new" => "Usage: veyra new <name> [--profile <profile>]\nCreates a new Veyra project in ./<name>.",
            "init" => "Usage: veyra init [--profile <profile>]\nInitializes a Veyra project in the current directory.",
            "run" => "Usage: veyra run [file.vey] [--project <dir>] [--profile <profile>] [-- args...]\nBuilds and runs the project or a single file.",
            "build" => "Usage: veyra build [file.vey] [--release] [--project <dir>] [--profile <profile>]\nCompiles to build/<configuration>/<name>.dll.",
            "check" => "Usage: veyra check [file.vey] [--project <dir>] [--profile <profile>]\nRuns lexer, parser and semantic analysis without code generation.",
            "clean" => "Usage: veyra clean [--project <dir>]\nRemoves build/ and obj/ outputs.",
            "transpile" => "Usage: veyra transpile [file.vey] [-o <file.cs|dir>]\nPrints or writes the generated C# source.",
            "format" => "Usage: veyra format [files|dirs...] [--check]\nFormats Veyra source with the active language profile.",
            "add" => "Usage: veyra add <Package>[@<version>]\nAdds a package dependency and restores it.",
            "remove" => "Usage: veyra remove <Package>\nRemoves a package dependency.",
            "restore" => "Usage: veyra restore\nRestores all package dependencies from veyra.toml.",
            "update" => "Usage: veyra update [Package]\nUpdates one or all package dependencies to the newest matching version.",
            "search" => "Usage: veyra search <query> [--take <n>]\nSearches the NuGet package index for matching packages. Veyra 1.2 does not host its own package registry.",
            "publish" => "Usage: veyra publish [--runtime <rid>|all] [--self-contained|--framework-dependent] [--single-file] [--aot] [--verbose] [-o <dir>]\nPublishes with dotnet publish into publish/<rid>/ by default. --runtime all publishes win-x64, win-arm64, linux-x64, linux-arm64, osx-x64 and osx-arm64.\n--runtime browser-wasm publishes a .NET WebAssembly application into publish/browser-wasm/ (requires the .NET wasm-tools workload).",
            "serve" => "Usage: veyra serve [--port <port>] [--output <dir>] [--project <dir>]\nServes publish/browser-wasm/ on http://127.0.0.1:8080/ by default. Loopback only; press Ctrl+C to stop.",
            "setup" => "Usage: veyra setup vscode|zed\nWrites editor configuration for Veyra projects.",
            "profile" => "Usage: veyra profile list|install <name|path>|create <name> [--extends <base>]|use <name>",
            "dotnet" => "Usage: veyra dotnet install [version] | path [dir] | bin --file <path>|--folder <dir> | remove [version] | list | info | use <version> | detect",
            "lsp" => "Usage: veyra lsp [--stdio]\nStarts the Veyra language server over stdin/stdout using the Language Server Protocol. Logs and diagnostics go to stderr.",
            _ => "Unknown command.",
        };
        output.WriteLine(text);
    }

    private static void PrintHelp(TextWriter output)
    {
        output.WriteLine("Veyra programming language toolchain");
        output.WriteLine();
        output.WriteLine("Usage: veyra <command> [options]");
        output.WriteLine();
        output.WriteLine("Project commands:");
        output.WriteLine("  new <name> [--profile <p>]   Create a new project");
        output.WriteLine("  init [--profile <p>]         Initialize a project in the current directory");
        output.WriteLine("  run [file.vey] [-- args]     Build and run the project or a file");
        output.WriteLine("  build [--release]            Compile the project");
        output.WriteLine("  check                        Run semantic checks only");
        output.WriteLine("  clean                        Remove build outputs");
        output.WriteLine("  transpile [-o <path>]        Print or write the generated C#");
        output.WriteLine("  format [--check]             Format source files");
        output.WriteLine("  publish [--runtime <rid>|all] Publish for one runtime or all six supported runtimes");
        output.WriteLine("  publish --single-file        Publish one executable with assets and native libraries bundled");
        output.WriteLine("  publish --runtime browser-wasm Publish a .NET WebAssembly browser application");
        output.WriteLine("  serve [--port <port>]        Serve browser-WASM output on loopback");
        output.WriteLine("  setup vscode|zed             Write editor configuration");
        output.WriteLine("  lsp [--stdio]                Start the standalone language server (LSP over stdio)");
        output.WriteLine();
        output.WriteLine("Package commands:");
        output.WriteLine("  add <Pkg[@ver]>              Add and restore a dependency");
        output.WriteLine("  remove <Pkg>                 Remove a dependency");
        output.WriteLine("  restore                      Restore dependencies");
        output.WriteLine("  update [Pkg]                 Update dependencies");
        output.WriteLine("  search <query> [--take <n>]  Search the NuGet package index");
        output.WriteLine();
        output.WriteLine("Language profiles:");
        output.WriteLine("  profile list                 List profiles");
        output.WriteLine("  profile install <name|path>  Install a profile (does not select it)");
        output.WriteLine("  profile create <name> [--extends <base>]");
        output.WriteLine("  profile use <name>           Select the project profile");
        output.WriteLine();
        output.WriteLine(".NET SDK management:");
        output.WriteLine("  dotnet install [version]     Install a managed .NET SDK");
        output.WriteLine("  dotnet path [dir]            Show or set the managed SDK directory");
        output.WriteLine("  dotnet bin --file <path> | --folder <dir>");
        output.WriteLine("  dotnet remove [version]      Remove managed SDKs (never external ones)");
        output.WriteLine("  dotnet list | info | detect");
        output.WriteLine("  dotnet use <version>         Pin an SDK in global.json");
        output.WriteLine();
        output.WriteLine("  --version                    Show the version");
        output.WriteLine("  help <command>               Show command help");
    }
}
