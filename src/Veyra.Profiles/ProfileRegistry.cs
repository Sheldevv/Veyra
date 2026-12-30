using System.Text.RegularExpressions;
using Veyra.Core;
using Veyra.Core.Diagnostics;
using Veyra.Core.Symbols;

namespace Veyra.Profiles;

public sealed record ProfileInfo(
    string Name,
    string BaseName,
    string Description,
    BlockStyle BlockStyle,
    bool IsBuiltIn,
    string? SourcePath,
    string Version);

/// <summary>Discovers, validates, resolves and installs language profiles.</summary>
public sealed class ProfileRegistry
{
    private readonly Dictionary<string, ProfilePatch> _builtInPatches = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ProfilePatch> _patches = new(StringComparer.OrdinalIgnoreCase);
    private readonly LanguageProfile _defaultProfile;
    private readonly List<Diagnostic> _loadDiagnostics = new();
    private readonly List<string> _directories = new();

    public IReadOnlyList<Diagnostic> LoadDiagnostics => _loadDiagnostics;
    public IReadOnlyList<string> ProfileDirectories => _directories;
    public string? ProjectDirectory { get; }

    public static string DefaultUserProfileDirectory
    {
        get
        {
            var home = Environment.GetEnvironmentVariable("VEYRA_HOME");
            if (string.IsNullOrWhiteSpace(home))
                home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".veyra");
            return Path.Combine(home, "profiles");
        }
    }

    public ProfileRegistry(string? projectDirectory = null, string? userProfileDirectory = null, IEnumerable<string>? extraDirectories = null)
    {
        ProjectDirectory = projectDirectory;
        _defaultProfile = BuiltInProfiles.CreateDefault();
        _builtInPatches[BuiltInProfiles.PythonName] = BuiltInProfiles.CreatePythonPatch();
        _builtInPatches[BuiltInProfiles.LuaName] = BuiltInProfiles.CreateLuaPatch();
        _builtInPatches["JavaScript"] = BuiltInProfiles.CreateJavaScriptExamplePatch();
        foreach (var patch in _builtInPatches)
            _patches[patch.Key] = patch.Value;

        var userDir = userProfileDirectory ?? DefaultUserProfileDirectory;
        AddDirectory(userDir, required: false);
        if (!string.IsNullOrWhiteSpace(projectDirectory))
            AddDirectory(Path.Combine(projectDirectory!, "profiles"), required: false);
        if (extraDirectories is not null)
        {
            foreach (var dir in extraDirectories)
                AddDirectory(dir, required: false);
        }
    }

    private void AddDirectory(string directory, bool required)
    {
        if (!Directory.Exists(directory))
        {
            if (required)
            {
                _loadDiagnostics.Add(new Diagnostic("VEY4203", DiagnosticSeverity.Error, $"Profile directory '{directory}' does not exist.", SourceSpan.Synthetic()));
            }
            return;
        }
        _directories.Add(directory);
        var seenInThisDirectory = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in Directory.EnumerateFiles(directory, "*.langdef").OrderBy(f => f, StringComparer.Ordinal))
        {
            var result = LangdefParser.ParseFile(file);
            foreach (var diagnostic in result.Diagnostics)
            {
                if (diagnostic.Severity == DiagnosticSeverity.Error)
                    _loadDiagnostics.Add(diagnostic);
            }
            foreach (var patch in result.Profiles)
            {
                if (!seenInThisDirectory.Add(patch.Name))
                {
                    _loadDiagnostics.Add(new Diagnostic("VEY4210", DiagnosticSeverity.Error,
                        $"Duplicate profile '{patch.Name}' in '{file}'.", patch.NameSpan));
                    continue;
                }
                _patches[patch.Name] = patch;
            }
        }
    }

    public IEnumerable<string> AvailableNames()
    {
        var ordered = new List<string> { BuiltInProfiles.DefaultName };
        ordered.AddRange(BuiltInProfiles.Names.Skip(1));
        ordered.AddRange(_patches.Keys
            .Where(k => !ordered.Contains(k, StringComparer.OrdinalIgnoreCase))
            .OrderBy(k => k, StringComparer.OrdinalIgnoreCase));
        return ordered.Distinct(StringComparer.OrdinalIgnoreCase);
    }

    public LanguageProfile? Resolve(string name, DiagnosticBag diagnostics)
    {
        var key = name.Trim();
        if (key.Equals(BuiltInProfiles.DefaultName, StringComparison.OrdinalIgnoreCase))
            return _defaultProfile.Clone();

        if (!_patches.TryGetValue(key, out var patch))
        {
            diagnostics.Error("VEY4200", $"Unknown language profile '{name}'. Available profiles: {string.Join(", ", AvailableNames())}.", SourceSpan.Synthetic());
            return null;
        }

        var visiting = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return ResolvePatch(patch, visiting, diagnostics);
    }

    private LanguageProfile? ResolvePatch(ProfilePatch patch, HashSet<string> visiting, DiagnosticBag diagnostics)
    {
        if (!visiting.Add(patch.Name))
        {
            diagnostics.Error("VEY4202", $"Profile inheritance cycle detected at '{patch.Name}'.", patch.NameSpan.FilePath.Length > 0 ? patch.NameSpan : SourceSpan.Synthetic());
            return null;
        }

        LanguageProfile baseProfile;
        var baseName = patch.BaseName ?? BuiltInProfiles.DefaultName;
        if (baseName.Equals(BuiltInProfiles.DefaultName, StringComparison.OrdinalIgnoreCase))
        {
            baseProfile = _defaultProfile.Clone();
        }
        else if (_patches.TryGetValue(baseName, out var basePatch))
        {
            var resolved = ResolvePatch(basePatch, visiting, diagnostics);
            if (resolved is null) return null;
            baseProfile = resolved;
        }
        else
        {
            diagnostics.Error("VEY4201", $"Profile '{patch.Name}' extends unknown profile '{baseName}'.", patch.BaseSpan.FilePath.Length > 0 ? patch.BaseSpan : SourceSpan.Synthetic());
            return null;
        }

        var result = baseProfile.Clone();
        result.Name = patch.Name;
        result.BaseName = patch.BaseName ?? BuiltInProfiles.DefaultName;
        if (patch.Description.Length > 0) result.Description = patch.Description;
        if (patch.Version is not null) result.Version = patch.Version;
        if (patch.BlockStyle is not null) result.BlockStyle = patch.BlockStyle.Value;
        if (patch.MutableTemplates is not null) result.MutableTemplates = new List<VariableTemplate>(patch.MutableTemplates);
        if (patch.ImmutableTemplates is not null) result.ImmutableTemplates = new List<VariableTemplate>(patch.ImmutableTemplates);
        foreach (var keyword in patch.Keywords)
            result.Keywords[keyword.Key] = keyword.Value;
        foreach (var scope in patch.ScopeMappings)
            result.ScopeMappings[scope.Key] = scope.Value;
        result.SourcePath = patch.SourcePath;
        result.IsBuiltIn = patch.IsBuiltIn;
        return result;
    }

    public IReadOnlyList<ProfileInfo> ListProfiles()
    {
        var names = new List<string> { BuiltInProfiles.DefaultName };
        names.AddRange(BuiltInProfiles.Names.Skip(1));
        names.AddRange(_patches.Keys
            .Where(k => !names.Contains(k, StringComparer.OrdinalIgnoreCase))
            .OrderBy(k => k, StringComparer.OrdinalIgnoreCase));

        var result = new List<ProfileInfo>();
        foreach (var name in names)
        {
            var scratch = new DiagnosticBag();
            var resolved = Resolve(name, scratch);
            if (resolved is null) continue;
            var patch = _patches.TryGetValue(name, out var p) ? p : null;
            var isBuiltIn = patch?.IsBuiltIn ?? true;
            result.Add(new ProfileInfo(
                resolved.Name,
                resolved.BaseName ?? "(none)",
                resolved.Description ?? "",
                resolved.BlockStyle,
                isBuiltIn,
                resolved.SourcePath,
                resolved.Version));
        }
        return result;
    }

    /// <summary>Returns the built-in profile with the given name, or null if it is not built in.</summary>
    public LanguageProfile? ResolveBuiltIn(string name)
    {
        if (name.Equals(BuiltInProfiles.DefaultName, StringComparison.OrdinalIgnoreCase))
            return _defaultProfile.Clone();
        if (_builtInPatches.TryGetValue(name, out var patch))
            return ResolvePatch(patch, new HashSet<string>(StringComparer.OrdinalIgnoreCase), new DiagnosticBag());
        return null;
    }

    /// <summary>Writes the built-in definition of a profile into a profile directory. Does not select it.</summary>
    public string? InstallBuiltIn(string name, string targetDirectory, DiagnosticBag diagnostics)
    {
        if (name.Equals(BuiltInProfiles.DefaultName, StringComparison.OrdinalIgnoreCase))
        {
            diagnostics.Error("VEY4211", "The built-in 'Default' profile cannot be installed or overridden.", SourceSpan.Synthetic());
            return null;
        }
        var builtIn = ResolveBuiltIn(name);
        if (builtIn is null)
        {
            diagnostics.Error("VEY4212", $"'{name}' is not a built-in profile. Use a path to a .langdef file to install a custom profile.", SourceSpan.Synthetic());
            return null;
        }
        try
        {
            Directory.CreateDirectory(targetDirectory);
            var fileName = name.ToLowerInvariant() + ".langdef";
            var path = Path.Combine(targetDirectory, fileName);
            File.WriteAllText(path, builtIn.ToLangdef());
            return path;
        }
        catch (IOException ex)
        {
            diagnostics.Error("VEY4213", $"Cannot install profile '{name}': {ex.Message}", SourceSpan.Synthetic());
            return null;
        }
    }

    public bool IsBuiltInName(string name) =>
        BuiltInProfiles.Names.Contains(name, StringComparer.OrdinalIgnoreCase) || name.Equals("JavaScript", StringComparison.OrdinalIgnoreCase);

    private static readonly Regex ProfileNameRegex = new("^[A-Za-z_][A-Za-z0-9_-]*$", RegexOptions.Compiled);

    /// <summary>Creates a new profile file that extends the given base profile. Does not select it.</summary>
    public string? CreateProfile(string name, string targetDirectory, string baseName, DiagnosticBag diagnostics)
    {
        if (!ProfileNameRegex.IsMatch(name))
        {
            diagnostics.Error("VEY4214", $"Invalid profile name '{name}'. Use letters, digits, '_' or '-'.", SourceSpan.Synthetic());
            return null;
        }
        if (name.Equals(BuiltInProfiles.DefaultName, StringComparison.OrdinalIgnoreCase) || IsBuiltInName(name))
        {
            diagnostics.Error("VEY4215", $"'{name}' is a built-in profile name. Choose a new name, or use 'veyra profile install {name}' to customize a copy.", SourceSpan.Synthetic());
            return null;
        }
        var baseProfile = Resolve(baseName, diagnostics);
        if (baseProfile is null) return null;

        var style = baseProfile.BlockStyle switch
        {
            BlockStyle.Layout => "layout",
            BlockStyle.Keyword => "keyword",
            _ => "brace",
        };
        var mutable = baseProfile.MutableTemplates.FirstOrDefault()?.Raw ?? "{name} {:type?} = {value}";
        var immutable = baseProfile.ImmutableTemplates.FirstOrDefault()?.Raw ?? "const {name} {:type?} = {value}";
        var content =
            $"profile \"{name}\" extends \"{baseProfile.Name}\" {{\n" +
            $"    description = \"{name} language profile\"\n" +
            "    syntax {\n" +
            $"        block_style = \"{style}\"\n" +
            "        variable {\n" +
            $"            mutable = \"{mutable.Replace("\\", "\\\\").Replace("\"", "\\\"")}\"\n" +
            $"            immutable = \"{immutable.Replace("\\", "\\\\").Replace("\"", "\\\"")}\"\n" +
            "        }\n" +
            "    }\n" +
            "}\n";
        try
        {
            Directory.CreateDirectory(targetDirectory);
            var path = Path.Combine(targetDirectory, name + ".langdef");
            File.WriteAllText(path, content);
            return path;
        }
        catch (IOException ex)
        {
            diagnostics.Error("VEY4216", $"Cannot create profile '{name}': {ex.Message}", SourceSpan.Synthetic());
            return null;
        }
    }
}
