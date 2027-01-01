namespace Veyra.Core;

/// <summary>Names of the Veyra standard-library modules and their runtime implementation types.</summary>
public static class StandardLibrary
{
    public static readonly IReadOnlyList<string> ModuleNames = new[]
    {
        "io", "text", "collections", "math", "time", "json", "env", "browser",
    };

    private static readonly Dictionary<string, string> RuntimeClasses = new(StringComparer.Ordinal)
    {
        ["io"] = "Io",
        ["text"] = "Text",
        ["collections"] = "Collections",
        ["math"] = "Math",
        ["time"] = "Time",
        ["json"] = "Json",
        ["env"] = "Env",
        ["browser"] = "Browser",
    };

    public static bool IsLegacyTarget(string target) => target == "std";

    /// <summary>Accepts a module name such as <c>io</c> or a target such as <c>std.io</c>.</summary>
    public static bool TryGetModule(string target, out string module)
    {
        module = "";
        var name = target.StartsWith("std.", StringComparison.Ordinal) ? target["std.".Length..] : target;
        if (!RuntimeClasses.ContainsKey(name)) return false;
        module = name;
        return true;
    }

    public static bool IsModule(string target) =>
        TryGetModule(target, out _);

    public static string RuntimeTypeName(string module) =>
        "global::Veyra.Std." + RuntimeClasses[module];

    public static string MetadataTypeName(string module) =>
        "Veyra.Std." + RuntimeClasses[module];
}
