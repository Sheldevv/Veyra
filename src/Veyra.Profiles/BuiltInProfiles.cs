using Veyra.Core;
using Veyra.Core.Diagnostics;
using Veyra.Core.Symbols;

namespace Veyra.Profiles;

/// <summary>The three built-in Veyra language profiles: Default, Python and Lua.</summary>
public static class BuiltInProfiles
{
    public const string DefaultName = "Default";
    public const string PythonName = "Python";
    public const string LuaName = "Lua";

    public static IReadOnlyList<string> Names { get; } = new[] { DefaultName, PythonName, LuaName };

    public static LanguageProfile CreateDefault()
    {
        VariableTemplate Parse(string raw, bool immutable)
        {
            var t = VariableTemplate.TryParse(raw, immutable, null, SourceSpan.Synthetic());
            if (t is null)
            {
                // Defensive: a broken built-in is an internal error.
                throw new InvalidOperationException($"Built-in template failed to parse: {raw}");
            }
            return t;
        }

        return new LanguageProfile
        {
            Name = DefaultName,
            Description = "Brace syntax (default Veyra)",
            Version = "1.0",
            BlockStyle = BlockStyle.Brace,
            BaseName = null,
            IsBuiltIn = true,
            Keywords = new Dictionary<string, string>(StringComparer.Ordinal),
            MutableTemplates = new List<VariableTemplate>
            {
                Parse("{name} {:type?} = {value}", false),
                Parse("{name} {:type}", false),
            },
            ImmutableTemplates = new List<VariableTemplate>
            {
                Parse("const {name} {:type?} = {value}", true),
                Parse("const {name} {:type}", true),
            },
            ScopeMappings = new Dictionary<string, VariableScopeKind>(StringComparer.Ordinal),
        };
    }

    public static ProfilePatch CreatePythonPatch()
    {
        var patch = new ProfilePatch
        {
            Name = PythonName,
            BaseName = DefaultName,
            Description = "Indentation-based syntax (Python style)",
            BlockStyle = BlockStyle.Layout,
            IsBuiltIn = true,
        };
        patch.MutableTemplates = new List<VariableTemplate>
        {
            VariableTemplate.TryParse("{name} {:type?} = {value}", false, null, SourceSpan.Synthetic())!,
            VariableTemplate.TryParse("{name} {:type}", false, null, SourceSpan.Synthetic())!,
        };
        patch.ImmutableTemplates = new List<VariableTemplate>
        {
            VariableTemplate.TryParse("const {name} {:type?} = {value}", true, null, SourceSpan.Synthetic())!,
            VariableTemplate.TryParse("const {name} {:type}", true, null, SourceSpan.Synthetic())!,
        };
        patch.Keywords["function"] = "def";
        patch.Keywords["catch"] = "except";
        patch.Keywords["throw"] = "raise";
        patch.Keywords["elif"] = "elif";
        patch.Keywords["true"] = "True";
        patch.Keywords["false"] = "False";
        patch.Keywords["null"] = "None";
        patch.Keywords["and"] = "and";
        patch.Keywords["or"] = "or";
        patch.Keywords["not"] = "not";
        return patch;
    }

    public static ProfilePatch CreateLuaPatch()
    {
        var patch = new ProfilePatch
        {
            Name = LuaName,
            BaseName = DefaultName,
            Description = "Keyword-delimited syntax (Lua style)",
            BlockStyle = BlockStyle.Keyword,
            IsBuiltIn = true,
        };
        patch.MutableTemplates = new List<VariableTemplate>
        {
            VariableTemplate.TryParse("local {name} {:type?} = {value}", false, null, SourceSpan.Synthetic())!,
            VariableTemplate.TryParse("local {name} {:type}", false, null, SourceSpan.Synthetic())!,
            VariableTemplate.TryParse("{name} {:type?} = {value}", false, null, SourceSpan.Synthetic())!,
            VariableTemplate.TryParse("{name} {:type}", false, null, SourceSpan.Synthetic())!,
        };
        patch.ImmutableTemplates = new List<VariableTemplate>
        {
            VariableTemplate.TryParse("const {name} {:type?} = {value}", true, null, SourceSpan.Synthetic())!,
            VariableTemplate.TryParse("const {name} {:type}", true, null, SourceSpan.Synthetic())!,
        };
        patch.Keywords["function"] = "function";
        patch.Keywords["elif"] = "elseif";
        patch.Keywords["then"] = "then";
        patch.Keywords["do"] = "do";
        patch.Keywords["end"] = "end";
        patch.Keywords["and"] = "and";
        patch.Keywords["or"] = "or";
        patch.Keywords["not"] = "not";
        return patch;
    }

    public static ProfilePatch CreateJavaScriptExamplePatch()
    {
        // A built-in convenience profile mirroring the JavaScript-style example in the language specification.
        var patch = new ProfilePatch
        {
            Name = "JavaScript",
            BaseName = DefaultName,
            Description = "Brace syntax with let/var/const declarations",
            BlockStyle = BlockStyle.Brace,
            IsBuiltIn = true,
        };
        patch.MutableTemplates = new List<VariableTemplate>
        {
            VariableTemplate.TryParse("let {name} {:type?} = {value}", false, null, SourceSpan.Synthetic())!,
            VariableTemplate.TryParse("let {name} {:type}", false, null, SourceSpan.Synthetic())!,
            VariableTemplate.TryParse("var {name} {:type?} = {value}", false, null, SourceSpan.Synthetic())!,
            VariableTemplate.TryParse("var {name} {:type}", false, null, SourceSpan.Synthetic())!,
        };
        patch.ImmutableTemplates = new List<VariableTemplate>
        {
            VariableTemplate.TryParse("const {name} {:type?} = {value}", true, null, SourceSpan.Synthetic())!,
        };
        patch.ScopeMappings["let"] = VariableScopeKind.Block;
        patch.ScopeMappings["var"] = VariableScopeKind.Function;
        return patch;
    }
}
