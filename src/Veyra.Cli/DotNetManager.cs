using System.Diagnostics;
using System.Text.Json;

namespace Veyra.Cli;

public sealed class DotNetInstallation
{
    public string Path { get; set; } = "";
    public string Version { get; set; } = "";
    /// <summary>"managed" (installed by Veyra) or "external" (registered, never removed by Veyra).</summary>
    public string Source { get; set; } = "managed";
}

public sealed class DotNetRegistry
{
    public string ManagedRoot { get; set; } = "";
    public List<DotNetInstallation> Installations { get; set; } = new();
}

/// <summary>Detects, registers and manages .NET SDK installations for Veyra.</summary>
public static class DotNetManager
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    public static string VeyraHome
    {
        get
        {
            var home = Environment.GetEnvironmentVariable("VEYRA_HOME");
            if (string.IsNullOrWhiteSpace(home))
                home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".veyra");
            return home;
        }
    }

    public static string RegistryPath => Path.Combine(VeyraHome, "dotnet.json");
    public static string DotNetHostName => OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet";

    public static DotNetRegistry LoadRegistry()
    {
        var defaults = new DotNetRegistry { ManagedRoot = Path.Combine(VeyraHome, "dotnet") };
        try
        {
            if (!File.Exists(RegistryPath)) return defaults;
            var loaded = JsonSerializer.Deserialize<DotNetRegistry>(File.ReadAllText(RegistryPath), JsonOptions);
            if (loaded is null) return defaults;
            if (string.IsNullOrWhiteSpace(loaded.ManagedRoot)) loaded.ManagedRoot = defaults.ManagedRoot;
            return loaded;
        }
        catch
        {
            return defaults;
        }
    }

    public static void SaveRegistry(DotNetRegistry registry)
    {
        Directory.CreateDirectory(VeyraHome);
        File.WriteAllText(RegistryPath, JsonSerializer.Serialize(registry, JsonOptions));
    }

    public static string? FindHostInDirectory(string directory)
    {
        if (string.IsNullOrWhiteSpace(directory)) return null;
        var candidate = System.IO.Path.Combine(directory, DotNetHostName);
        return File.Exists(candidate) ? System.IO.Path.GetFullPath(candidate) : null;
    }

    public static string? QueryVersion(string hostPath, string? workingDirectory = null)
    {
        try
        {
            var info = new ProcessStartInfo(hostPath, "--version")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = workingDirectory ?? Directory.GetCurrentDirectory(),
            };
            using var process = Process.Start(info);
            if (process is null) return null;
            var output = process.StandardOutput.ReadToEnd().Trim();
            process.WaitForExit(15000);
            return process.ExitCode == 0 && output.Length > 0 ? output : null;
        }
        catch
        {
            return null;
        }
    }

    public static string? FindSystemDotNet()
    {
        var envRoot = Environment.GetEnvironmentVariable("DOTNET_ROOT");
        if (!string.IsNullOrWhiteSpace(envRoot))
        {
            var host = FindHostInDirectory(envRoot!);
            if (host is not null) return host;
        }
        var path = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var directory in path.Split(System.IO.Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var host = FindHostInDirectory(directory.Trim('"'));
            if (host is not null) return host;
        }
        return null;
    }

    public static string? ReadGlobalJsonVersion(string directory)
    {
        var current = System.IO.Path.GetFullPath(directory);
        while (!string.IsNullOrEmpty(current))
        {
            var globalJson = System.IO.Path.Combine(current, "global.json");
            if (File.Exists(globalJson))
            {
                try
                {
                    using var document = JsonDocument.Parse(File.ReadAllText(globalJson));
                    if (document.RootElement.TryGetProperty("sdk", out var sdk) &&
                        sdk.TryGetProperty("version", out var version) &&
                        version.ValueKind == JsonValueKind.String)
                    {
                        return version.GetString();
                    }
                }
                catch
                {
                    // Ignore malformed global.json; the SDK will report it.
                }
                return null;
            }
            var parent = System.IO.Path.GetDirectoryName(current);
            if (parent == current) break;
            current = parent ?? "";
        }
        return null;
    }

    /// <summary>Returns the dotnet host Veyra should use for the given project.</summary>
    public static string ResolveDotNetHost(string? projectDirectory = null)
    {
        var envOverride = Environment.GetEnvironmentVariable("VEYRA_DOTNET");
        if (!string.IsNullOrWhiteSpace(envOverride) && File.Exists(envOverride)) return System.IO.Path.GetFullPath(envOverride!);

        var registry = LoadRegistry();
        var requested = ReadGlobalJsonVersion(projectDirectory ?? Directory.GetCurrentDirectory());
        if (!string.IsNullOrWhiteSpace(requested))
        {
            var match = registry.Installations
                .Where(i => i.Version.StartsWith(requested!, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(i => i.Version, StringComparer.Ordinal)
                .FirstOrDefault();
            if (match is not null)
            {
                var host = FindHostInDirectory(match.Path);
                if (host is not null) return host;
            }
        }
        foreach (var installation in registry.Installations.Where(i => i.Source == "managed"))
        {
            var host = FindHostInDirectory(installation.Path);
            if (host is not null) return host;
        }
        var system = FindSystemDotNet();
        if (system is not null) return system;
        return DotNetHostName;
    }

    public static int Install(string? version, TextWriter output)
    {
        var registry = LoadRegistry();
        Directory.CreateDirectory(registry.ManagedRoot);
        var channel = string.IsNullOrWhiteSpace(version) ? "LTS" : version!.Trim();
        var isWindows = OperatingSystem.IsWindows();
        var scriptPath = System.IO.Path.Combine(System.IO.Path.GetTempPath(), isWindows ? "dotnet-install.ps1" : "dotnet-install.sh");
        var url = isWindows ? "https://dot.net/v1/dotnet-install.ps1" : "https://dot.net/v1/dotnet-install.sh";
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
            var bytes = http.GetByteArrayAsync(url).GetAwaiter().GetResult();
            File.WriteAllBytes(scriptPath, bytes);
        }
        catch (Exception ex)
        {
            output.WriteLine($"error VEY5501: Cannot download the .NET install script from {url}: {ex.Message}");
            output.WriteLine("Check your network connection, or register an existing SDK with 'veyra dotnet bin --file <path>'.");
            return 1;
        }

        string fileName;
        string arguments;
        if (isWindows)
        {
            fileName = "powershell";
            arguments = $"-NoProfile -ExecutionPolicy Bypass -File \"{scriptPath}\" -Channel {channel} -InstallDir \"{registry.ManagedRoot}\" -NoPath";
        }
        else
        {
            fileName = "bash";
            arguments = $"\"{scriptPath}\" --channel {channel} --install-dir \"{registry.ManagedRoot}\" --no-path";
        }
        output.WriteLine($"Installing .NET SDK ({channel}) into {registry.ManagedRoot}...");
        try
        {
            var info = new ProcessStartInfo(fileName, arguments) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            using var process = Process.Start(info);
            if (process is null)
            {
                output.WriteLine("error VEY5502: Cannot start the .NET install script.");
                return 1;
            }
            var stdout = process.StandardOutput.ReadToEnd();
            var stderr = process.StandardError.ReadToEnd();
            process.WaitForExit();
            if (process.ExitCode != 0)
            {
                output.WriteLine($"error VEY5502: .NET SDK installation failed (exit code {process.ExitCode}).");
                if (!string.IsNullOrWhiteSpace(stderr)) output.WriteLine(stderr.Trim());
                else if (!string.IsNullOrWhiteSpace(stdout)) output.WriteLine(stdout.Trim());
                return 1;
            }
        }
        catch (Exception ex)
        {
            output.WriteLine($"error VEY5502: Cannot run the .NET install script: {ex.Message}");
            return 1;
        }

        var host = FindHostInDirectory(registry.ManagedRoot);
        var detected = host is not null ? QueryVersion(host) : null;
        if (host is null || detected is null)
        {
            output.WriteLine($"error VEY5503: Installation finished but no .NET host was found in {registry.ManagedRoot}.");
            return 1;
        }
        var existing = registry.Installations.FirstOrDefault(i => i.Path == registry.ManagedRoot && i.Version == detected);
        if (existing is null)
        {
            registry.Installations.Add(new DotNetInstallation { Path = registry.ManagedRoot, Version = detected, Source = "managed" });
        }
        else
        {
            existing.Source = "managed";
        }
        SaveRegistry(registry);
        output.WriteLine($"Installed .NET SDK {detected} (managed) at {registry.ManagedRoot}");
        return 0;
    }

    public static int RegisterBinary(string? file, string? folder, TextWriter output)
    {
        string? host = null;
        if (!string.IsNullOrWhiteSpace(file))
        {
            var full = System.IO.Path.GetFullPath(file!);
            if (!File.Exists(full))
            {
                output.WriteLine($"error VEY5510: File '{file}' was not found.");
                return 1;
            }
            host = full;
        }
        else if (!string.IsNullOrWhiteSpace(folder))
        {
            host = FindHostInDirectory(System.IO.Path.GetFullPath(folder!));
            if (host is null)
            {
                output.WriteLine($"error VEY5511: No {DotNetHostName} was found in folder '{folder}'.");
                return 1;
            }
        }
        else
        {
            output.WriteLine("error VEY5512: Specify --file <path> or --folder <directory>.");
            return 1;
        }
        var directory = System.IO.Path.GetDirectoryName(host!)!;
        var version = QueryVersion(host!) ?? "unknown";
        var registry = LoadRegistry();
        var existing = registry.Installations.FirstOrDefault(i =>
            string.Equals(System.IO.Path.GetFullPath(i.Path), directory, StringComparison.OrdinalIgnoreCase) && i.Version == version);
        if (existing is null)
        {
            registry.Installations.Add(new DotNetInstallation { Path = directory, Version = version, Source = "external" });
        }
        SaveRegistry(registry);
        output.WriteLine($"Registered external .NET SDK {version} at {directory} (never removed by Veyra).");
        return 0;
    }

    public static int Remove(string? version, TextWriter output)
    {
        var registry = LoadRegistry();
        var removed = 0;
        var kept = 0;
        foreach (var installation in registry.Installations.ToList())
        {
            var matches = string.IsNullOrWhiteSpace(version) || installation.Version.StartsWith(version!.Trim(), StringComparison.OrdinalIgnoreCase);
            if (!matches) continue;
            if (installation.Source != "managed")
            {
                kept++;
                output.WriteLine($"Skipped external installation {installation.Version} at {installation.Path} (Veyra never removes external SDKs).");
                continue;
            }
            registry.Installations.Remove(installation);
            removed++;
            var stillUsed = registry.Installations.Any(i => string.Equals(System.IO.Path.GetFullPath(i.Path), System.IO.Path.GetFullPath(installation.Path), StringComparison.OrdinalIgnoreCase));
            if (!stillUsed && Directory.Exists(installation.Path))
            {
                try
                {
                    Directory.Delete(installation.Path, recursive: true);
                }
                catch (Exception ex)
                {
                    output.WriteLine($"warning VEY5513: Removed registration but could not delete '{installation.Path}': {ex.Message}");
                }
            }
        }
        SaveRegistry(registry);
        if (removed == 0 && kept == 0)
            output.WriteLine(string.IsNullOrWhiteSpace(version) ? "No .NET installations are registered with Veyra." : $"No registered .NET installation matches '{version}'.");
        else
            output.WriteLine($"Removed {removed} managed installation(s)" + (kept > 0 ? $"; kept {kept} external installation(s)." : "."));
        return 0;
    }

    public static int SetManagedRoot(string? directory, TextWriter output)
    {
        if (string.IsNullOrWhiteSpace(directory))
        {
            output.WriteLine($"Managed .NET root: {LoadRegistry().ManagedRoot}");
            return 0;
        }
        var registry = LoadRegistry();
        var full = System.IO.Path.GetFullPath(directory!);
        registry.ManagedRoot = full;
        Directory.CreateDirectory(full);
        SaveRegistry(registry);
        output.WriteLine($"Managed .NET root set to {full}");
        return 0;
    }

    public static int List(TextWriter output)
    {
        var registry = LoadRegistry();
        output.WriteLine($"Managed root: {registry.ManagedRoot}");
        if (registry.Installations.Count == 0)
        {
            output.WriteLine("No registered .NET installations. Run 'veyra dotnet install' or 'veyra dotnet detect'.");
            return 0;
        }
        foreach (var installation in registry.Installations.OrderBy(i => i.Source == "managed" ? 0 : 1).ThenBy(i => i.Version, StringComparer.Ordinal))
        {
            var kind = installation.Source == "managed" ? "managed " : "external";
            output.WriteLine($"  {kind}  {installation.Version,-16}  {installation.Path}");
        }
        return 0;
    }

    public static int Info(TextWriter output, string? projectDirectory = null)
    {
        var registry = LoadRegistry();
        var effective = ResolveDotNetHost(projectDirectory ?? Directory.GetCurrentDirectory());
        var version = QueryVersion(effective, projectDirectory) ?? "unknown";
        output.WriteLine($"Effective dotnet host: {effective}");
        output.WriteLine($"Effective SDK version: {version}");
        output.WriteLine($"Managed root: {registry.ManagedRoot}");
        output.WriteLine($"Registry file: {RegistryPath}");
        var system = FindSystemDotNet();
        output.WriteLine($"System dotnet: {system ?? "(not found)"}");
        var globalJson = ReadGlobalJsonVersion(projectDirectory ?? Directory.GetCurrentDirectory());
        output.WriteLine($"global.json SDK request: {globalJson ?? "(none)"}");
        return 0;
    }

    public static int Detect(TextWriter output)
    {
        var system = FindSystemDotNet();
        if (system is null)
        {
            output.WriteLine("error VEY5514: No .NET SDK was detected on PATH or DOTNET_ROOT.");
            return 1;
        }
        var version = QueryVersion(system) ?? "unknown";
        output.WriteLine($"Detected .NET SDK {version} at {system}");
        return 0;
    }

    public static int Use(string? version, TextWriter output, string? projectDirectory = null)
    {
        if (string.IsNullOrWhiteSpace(version))
        {
            output.WriteLine("error VEY5515: Specify an SDK version, for example: veyra dotnet use 10.0");
            return 1;
        }
        var registry = LoadRegistry();
        var requested = version!.Trim();
        var match = registry.Installations
            .Where(i => i.Version.StartsWith(requested, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(i => i.Version, StringComparer.Ordinal)
            .FirstOrDefault();
        var resolved = match?.Version ?? (requested.Contains('.') && requested.Count(c => c == '.') >= 2 ? requested : requested + ".100");
        var directory = projectDirectory ?? CompilerPipeline.FindProjectRoot(Directory.GetCurrentDirectory()) ?? Directory.GetCurrentDirectory();
        var path = System.IO.Path.Combine(directory, "global.json");
        var content = "{\n  \"sdk\": {\n    \"version\": \"" + resolved + "\",\n    \"rollForward\": \"latestFeature\"\n  }\n}\n";
        try
        {
            File.WriteAllText(path, content);
        }
        catch (IOException ex)
        {
            output.WriteLine($"error VEY5516: Cannot write '{path}': {ex.Message}");
            return 1;
        }
        output.WriteLine($"Pinned .NET SDK {resolved} in {path}");
        return 0;
    }
}
