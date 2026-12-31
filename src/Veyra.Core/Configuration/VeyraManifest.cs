using System.Text;
using System.Text.RegularExpressions;
using Veyra.Core.Diagnostics;

namespace Veyra.Core.Configuration;

/// <summary>The <c>veyra.toml</c> project manifest.</summary>
public sealed class VeyraManifest
{
    public const string FileName = "veyra.toml";
    public const string CurrentFormatVersion = "1";

    public string ProjectName { get; set; } = "";
    public string Version { get; set; } = "0.1.0";
    public string? Entry { get; set; }
    public string Profile { get; set; } = "Default";
    public string Target { get; set; } = "executable";
    public string Configuration { get; set; } = "Debug";
    public List<string> Sources { get; set; } = new() { "src" };
    public string TargetFramework { get; set; } = "net10.0";
    public string? PublishRuntime { get; set; }
    public bool PublishSelfContained { get; set; }
    public Dictionary<string, string> Dependencies { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> PackageSources { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Asset directories whose contents are copied to the output root and embedded for <c>Assets.load</c>.</summary>
    public List<string> AssetDirectories { get; set; } = new();
    /// <summary>Individual asset files copied using their project-relative path and embedded for <c>Assets.load</c>.</summary>
    public List<string> AssetFiles { get; set; } = new();
    public bool HasAssets => AssetDirectories.Count > 0 || AssetFiles.Count > 0;
    public int FormatVersion { get; set; } = 1;

    public bool IsLibrary => Target.Equals("library", StringComparison.OrdinalIgnoreCase);
    public bool IsRelease => Configuration.Equals("Release", StringComparison.OrdinalIgnoreCase);

    private static readonly Regex NameRegex = new("^[A-Za-z_][A-Za-z0-9_.-]*$", RegexOptions.Compiled);
    private static readonly Regex VersionRegex = new(@"^\d+\.\d+\.\d+(?:[-+][0-9A-Za-z.-]+)?$", RegexOptions.Compiled);
    private static readonly Regex FrameworkRegex = new(@"^net\d+\.\d+$", RegexOptions.Compiled);

    private static readonly HashSet<string> KnownKeys = new(StringComparer.Ordinal)
    {
        "project.name", "project.version", "project.entry",
        "language.profile",
        "build.target", "build.configuration", "build.sources",
        "dotnet.target_framework",
        "publish.runtime", "publish.self_contained",
        "assets.directories", "assets.files",
        "compiler.format_version",
    };

    public static string DefaultToml(string name) => new VeyraManifest { ProjectName = name }.ToToml();

    public string ToToml()
    {
        var sb = new StringBuilder();
        sb.AppendLine("[project]");
        sb.AppendLine($"name = \"{Escape(ProjectName)}\"");
        sb.AppendLine($"version = \"{Escape(Version)}\"");
        if (!string.IsNullOrWhiteSpace(Entry))
            sb.AppendLine($"entry = \"{Escape(Entry!)}\"");
        sb.AppendLine();
        sb.AppendLine("[language]");
        sb.AppendLine($"profile = \"{Escape(Profile)}\"");
        sb.AppendLine();
        sb.AppendLine("[build]");
        sb.AppendLine($"target = \"{Escape(Target)}\"");
        sb.AppendLine($"configuration = \"{Escape(Configuration)}\"");
        sb.AppendLine($"sources = [{string.Join(", ", Sources.Select(s => $"\"{Escape(s)}\""))}]");
        sb.AppendLine();
        sb.AppendLine("[dotnet]");
        sb.AppendLine($"target_framework = \"{Escape(TargetFramework)}\"");
        if (!string.IsNullOrWhiteSpace(PublishRuntime) || PublishSelfContained)
        {
            sb.AppendLine();
            sb.AppendLine("[publish]");
            if (!string.IsNullOrWhiteSpace(PublishRuntime))
                sb.AppendLine($"runtime = \"{Escape(PublishRuntime!)}\"");
            sb.AppendLine($"self_contained = {(PublishSelfContained ? "true" : "false")}");
        }
        if (HasAssets)
        {
            sb.AppendLine();
            sb.AppendLine("[assets]");
            if (AssetDirectories.Count > 0)
                sb.AppendLine($"directories = [{string.Join(", ", AssetDirectories.Select(s => $"\"{Escape(s)}\""))}]");
            if (AssetFiles.Count > 0)
                sb.AppendLine($"files = [{string.Join(", ", AssetFiles.Select(s => $"\"{Escape(s)}\""))}]");
        }
        sb.AppendLine();
        sb.AppendLine("[compiler]");
        sb.AppendLine($"format_version = {FormatVersion}");
        if (Dependencies.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("[dependencies]");
            foreach (var dependency in Dependencies.OrderBy(d => d.Key, StringComparer.OrdinalIgnoreCase))
                sb.AppendLine($"\"{Escape(dependency.Key)}\" = \"{Escape(dependency.Value)}\"");
        }
        if (PackageSources.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("[packages]");
            foreach (var source in PackageSources.OrderBy(s => s.Key, StringComparer.OrdinalIgnoreCase))
                sb.AppendLine($"\"{Escape(source.Key)}\" = \"{Escape(source.Value)}\"");
        }
        return sb.ToString();
    }

    private static string Escape(string value) => value.Replace("\\", "\\\\").Replace("\"", "\\\"");

    /// <summary>Loads and validates a manifest from disk. Returns null when the file cannot be read.</summary>
    public static VeyraManifest? Load(string path, DiagnosticBag diagnostics)
    {
        string text;
        try
        {
            text = File.ReadAllText(path);
        }
        catch (Exception ex)
        {
            diagnostics.Error("VEY5000", $"Cannot read manifest '{path}': {ex.Message}", SourceSpan.Synthetic());
            return null;
        }
        return Parse(text, path, diagnostics);
    }

    public static VeyraManifest? Parse(string text, string filePath, DiagnosticBag diagnostics)
    {
        var source = new SourceText(text, filePath);
        var doc = TomlDocument.Parse(source);
        foreach (var d in doc.Diagnostics) diagnostics.Add(d);
        if (doc.Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error))
            return null;

        var manifest = new VeyraManifest();

        string? GetString(string table, string key)
        {
            var entry = doc.Find(table, key);
            if (entry is null) return null;
            if (entry.Value is string s) return s;
            diagnostics.Error("VEY5011", $"Expected a string for '{table}.{key}'.", entry.Span);
            return null;
        }

        bool? GetBool(string table, string key)
        {
            var entry = doc.Find(table, key);
            if (entry is null) return null;
            if (entry.Value is bool b) return b;
            diagnostics.Error("VEY5011", $"Expected a boolean for '{table}.{key}'.", entry.Span);
            return null;
        }

        foreach (var entry in doc.Entries)
        {
            var fullKey = entry.Table.Length == 0 ? entry.Key : $"{entry.Table}.{entry.Key}";
            if (entry.Table == "dependencies" || entry.Table == "packages") continue;
            if (!KnownKeys.Contains(fullKey))
                diagnostics.Warning("VEY5010", $"Unknown manifest key '{fullKey}'.", entry.Span);
        }

        var nameEntry = doc.Find("project", "name");
        var name = GetString("project", "name");
        if (name is null)
        {
            diagnostics.Error("VEY5001", "Missing required key 'project.name'.", nameEntry?.Span ?? source.SpanOf(0, 1));
        }
        else if (!NameRegex.IsMatch(name))
        {
            diagnostics.Error("VEY5001", $"Invalid project name '{name}'. Use letters, digits, '_', '-' or '.'.", nameEntry!.Span);
        }
        else
        {
            manifest.ProjectName = name;
        }

        var versionEntry = doc.Find("project", "version");
        var version = GetString("project", "version");
        if (version is not null)
        {
            if (!VersionRegex.IsMatch(version))
                diagnostics.Error("VEY5002", $"Invalid version '{version}'. Expected semantic version (for example 0.1.0).", versionEntry!.Span);
            else
                manifest.Version = version;
        }

        var entryValue = GetString("project", "entry");
        if (entryValue is not null) manifest.Entry = entryValue;

        var profileEntry = doc.Find("language", "profile");
        var profile = GetString("language", "profile");
        if (profile is not null)
        {
            if (string.IsNullOrWhiteSpace(profile))
                diagnostics.Error("VEY5003", "Profile name must not be empty.", profileEntry!.Span);
            else
                manifest.Profile = profile;
        }

        var targetEntry = doc.Find("build", "target");
        var target = GetString("build", "target");
        if (target is not null)
        {
            if (target is not ("executable" or "library"))
                diagnostics.Error("VEY5004", $"Invalid build target '{target}'. Use 'executable' or 'library'.", targetEntry!.Span);
            else
                manifest.Target = target;
        }

        var configEntry = doc.Find("build", "configuration");
        var configuration = GetString("build", "configuration");
        if (configuration is not null)
        {
            if (configuration is not ("Debug" or "Release"))
                diagnostics.Error("VEY5005", $"Invalid build configuration '{configuration}'. Use 'Debug' or 'Release'.", configEntry!.Span);
            else
                manifest.Configuration = configuration;
        }

        var sourcesEntry = doc.Find("build", "sources");
        if (sourcesEntry is not null)
        {
            if (sourcesEntry.Value is List<object?> list && list.Count > 0 && list.All(v => v is string))
            {
                manifest.Sources = list.Select(v => (string)v!).ToList();
            }
            else
            {
                diagnostics.Error("VEY5006", "'build.sources' must be a non-empty array of strings.", sourcesEntry.Span);
            }
        }

        var tfmEntry = doc.Find("dotnet", "target_framework");
        var tfm = GetString("dotnet", "target_framework");
        if (tfm is not null)
        {
            if (!FrameworkRegex.IsMatch(tfm))
                diagnostics.Error("VEY5007", $"Invalid target framework '{tfm}'. Expected a value like 'net10.0'.", tfmEntry!.Span);
            else
                manifest.TargetFramework = tfm;
        }

        var runtime = GetString("publish", "runtime");
        if (runtime is not null) manifest.PublishRuntime = runtime;
        var selfContained = GetBool("publish", "self_contained");
        if (selfContained is not null) manifest.PublishSelfContained = selfContained.Value;

        List<string> GetStringList(string table, string key, string code, bool allowEmpty)
        {
            var values = new List<string>();
            var entry = doc.Find(table, key);
            if (entry is null) return values;
            if (entry.Value is List<object?> list && list.All(v => v is string) && (allowEmpty || list.Count > 0))
            {
                foreach (var value in list)
                {
                    var text = ((string)value!).Trim();
                    if (text.Length == 0)
                    {
                        diagnostics.Error(code, $"'{table}.{key}' must not contain empty paths.", entry.Span);
                        continue;
                    }
                    values.Add(text);
                }
            }
            else
            {
                var quantity = allowEmpty ? "an array of strings" : "a non-empty array of strings";
                diagnostics.Error(code, $"'{table}.{key}' must be {quantity}.", entry.Span);
            }
            return values;
        }

        manifest.AssetDirectories = GetStringList("assets", "directories", "VEY5456", allowEmpty: true);
        manifest.AssetFiles = GetStringList("assets", "files", "VEY5456", allowEmpty: true);

        var formatEntry = doc.Find("compiler", "format_version");
        if (formatEntry is not null)
        {
            if (formatEntry.Value is long v && v >= 1)
                manifest.FormatVersion = (int)v;
            else
                diagnostics.Error("VEY5012", "'compiler.format_version' must be a positive integer.", formatEntry.Span);
        }

        foreach (var dep in doc.InTable("dependencies"))
        {
            if (dep.Value is string depVersion && depVersion.Length > 0)
            {
                manifest.Dependencies[dep.Key] = depVersion;
            }
            else
            {
                diagnostics.Error("VEY5008", $"Dependency '{dep.Key}' must have a non-empty version string.", dep.Span);
            }
        }

        foreach (var sourceEntry in doc.InTable("packages"))
        {
            if (sourceEntry.Value is string sourceValue && sourceValue.Length > 0)
                manifest.PackageSources[sourceEntry.Key] = sourceValue;
            else
                diagnostics.Error("VEY5009", $"Package source '{sourceEntry.Key}' must have a URL or path string.", sourceEntry.Span);
        }

        return manifest;
    }
}
