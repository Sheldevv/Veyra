using System.Text;
using Veyra.Core.Configuration;
using Veyra.Core.Diagnostics;
using Veyra.Core.Symbols;
using Veyra.Profiles;

namespace Veyra.Cli;

/// <summary>Project scaffolding and editor integration (VS Code and Zed).</summary>
public static class ProjectSetup
{
    public static string HelloWorldSource(BlockStyle style) => style switch
    {
        BlockStyle.Layout =>
            "def main():\n" +
            "    print(\"Hello, Veyra!\")\n" +
            "\n" +
            "main()\n",
        BlockStyle.Keyword =>
            "function main()\n" +
            "    print(\"Hello, Veyra!\")\n" +
            "end\n" +
            "\n" +
            "main()\n",
        _ =>
            "fn main() {\n" +
            "    print(\"Hello, Veyra!\")\n" +
            "}\n" +
            "\n" +
            "main()\n",
    };

    public static string GitIgnore =>
        "build/\n" +
        "obj/\n" +
        "publish/\n" +
        "packages/\n" +
        ".veyra/\n";

    public static int NewProject(string name, string? profileName, TextWriter output, TextWriter error)
    {
        if (!IsValidProjectName(name))
        {
            error.WriteLine($"error VEY5100: Invalid project name '{name}'. Use letters, digits, '_', '-' or '.', starting with a letter or '_'.");
            return 1;
        }
        var directory = Path.GetFullPath(name);
        if (Directory.Exists(directory) && Directory.EnumerateFileSystemEntries(directory).Any())
        {
            error.WriteLine($"error VEY5101: Directory '{name}' already exists and is not empty.");
            return 1;
        }
        Directory.CreateDirectory(directory);
        return InitializeProject(directory, name, profileName, output, error, overwrite: false);
    }

    public static int InitProject(string? profileName, TextWriter output, TextWriter error)
    {
        var directory = Directory.GetCurrentDirectory();
        if (File.Exists(Path.Combine(directory, VeyraManifest.FileName)))
        {
            error.WriteLine($"error VEY5102: '{VeyraManifest.FileName}' already exists. This directory is already a Veyra project.");
            return 1;
        }
        var name = new DirectoryInfo(directory).Name;
        if (!IsValidProjectName(name)) name = "veyra_app";
        return InitializeProject(directory, name, profileName, output, error, overwrite: true);
    }

    private static int InitializeProject(string directory, string name, string? profileName, TextWriter output, TextWriter error, bool overwrite)
    {
        var registry = new ProfileRegistry(directory);
        var profileNameResolved = string.IsNullOrWhiteSpace(profileName) ? BuiltInProfiles.DefaultName : profileName!;
        var bag = new DiagnosticBag();
        var profile = registry.Resolve(profileNameResolved, bag);
        if (profile is null)
        {
            foreach (var diagnostic in bag.Items) error.WriteLine(diagnostic.Format());
            return 1;
        }
        var manifest = new VeyraManifest
        {
            ProjectName = name,
            Entry = "src/main.vey",
            Profile = profile.Name,
            Sources = new List<string> { "src" },
            AssetDirectories = new List<string> { "assets" },
        };
        File.WriteAllText(Path.Combine(directory, VeyraManifest.FileName), manifest.ToToml());
        var sourceDirectory = Path.Combine(directory, "src");
        Directory.CreateDirectory(sourceDirectory);
        var mainPath = Path.Combine(sourceDirectory, "main.vey");
        if (!File.Exists(mainPath) || overwrite)
            File.WriteAllText(mainPath, HelloWorldSource(profile.BlockStyle));
        var assetsDirectory = Path.Combine(directory, "assets");
        Directory.CreateDirectory(assetsDirectory);
        var keepPath = Path.Combine(assetsDirectory, ".gitkeep");
        if (!File.Exists(keepPath)) File.WriteAllText(keepPath, "");
        var gitIgnore = Path.Combine(directory, ".gitignore");
        if (!File.Exists(gitIgnore))
            File.WriteAllText(gitIgnore, GitIgnore);
        output.WriteLine($"Created Veyra project '{name}' in {directory}");
        output.WriteLine($"  Profile: {profile.Name}");
        output.WriteLine("  Files: veyra.toml, src/main.vey, assets/, .gitignore");
        output.WriteLine("Next: veyra run");
        return 0;
    }

    private static bool IsValidProjectName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        var first = name[0];
        if (!(char.IsLetter(first) || first == '_')) return false;
        return name.All(c => char.IsLetterOrDigit(c) || c is '_' or '-' or '.');
    }

    public static int SetupEditor(string editor, TextWriter output, TextWriter error)
    {
        var directory = CompilerPipeline.FindProjectRoot(Directory.GetCurrentDirectory()) ?? Directory.GetCurrentDirectory();
        switch (editor.ToLowerInvariant())
        {
            case "vscode":
            case "vs-code":
            case "code":
            {
                var vscode = Path.Combine(directory, ".vscode");
                Directory.CreateDirectory(vscode);
                File.WriteAllText(Path.Combine(vscode, "settings.json"),
                    "{\n" +
                    "  \"files.associations\": {\n" +
                    "    \"*.vey\": \"veyra\",\n" +
                    "    \"*.langdef\": \"veyra-langdef\"\n" +
                    "  },\n" +
                    "  \"files.eol\": \"\\n\",\n" +
                    "  \"editor.insertSpaces\": true,\n" +
                    "  \"editor.tabSize\": 4\n" +
                    "}\n");
                File.WriteAllText(Path.Combine(vscode, "tasks.json"),
                    "{\n" +
                    "  \"version\": \"2.0.0\",\n" +
                    "  \"tasks\": [\n" +
                    "    { \"label\": \"Veyra: build\", \"type\": \"shell\", \"command\": \"veyra build\", \"group\": \"build\", \"problemMatcher\": [] },\n" +
                    "    { \"label\": \"Veyra: run\", \"type\": \"shell\", \"command\": \"veyra run\", \"group\": { \"kind\": \"build\", \"isDefault\": true }, \"problemMatcher\": [] },\n" +
                    "    { \"label\": \"Veyra: check\", \"type\": \"shell\", \"command\": \"veyra check\", \"group\": \"test\", \"problemMatcher\": [] },\n" +
                    "    { \"label\": \"Veyra: format\", \"type\": \"shell\", \"command\": \"veyra format\", \"problemMatcher\": [] }\n" +
                    "  ]\n" +
                    "}\n");
                File.WriteAllText(Path.Combine(vscode, "extensions.json"),
                    "{\n  \"recommendations\": [\"veyra.veyra-language\"]\n}\n");
                output.WriteLine($"Configured VS Code support in {vscode}");
                output.WriteLine("  settings.json: .vey and .langdef file associations");
                output.WriteLine("  tasks.json: build, run, check and format tasks");
                output.WriteLine("  extensions.json: recommends the Veyra Language extension (veyra.veyra-language)");
                output.WriteLine("Install the extension from the release .vsix: code --install-extension <path-to-vsix>");
                return 0;
            }
            case "zed":
            {
                var zed = Path.Combine(directory, ".zed");
                Directory.CreateDirectory(zed);
                File.WriteAllText(Path.Combine(zed, "settings.json"),
                    "{\n" +
                    "  \"file_types\": {\n" +
                    "    \"Veyra\": [\"vey\"],\n" +
                    "    \"Veyra Profile\": [\"langdef\"]\n" +
                    "  },\n" +
                    "  \"languages\": {\n" +
                    "    \"Veyra\": {\n" +
                    "      \"tab_size\": 4,\n" +
                    "      \"hard_tabs\": false\n" +
                    "    }\n" +
                    "  }\n" +
                    "}\n");
                File.WriteAllText(Path.Combine(zed, "tasks.json"),
                    "[\n" +
                    "  { \"label\": \"Veyra: build\", \"command\": \"veyra\", \"args\": [\"build\"], \"cwd\": \"$ZED_WORKTREE_ROOT\" },\n" +
                    "  { \"label\": \"Veyra: run\", \"command\": \"veyra\", \"args\": [\"run\"], \"cwd\": \"$ZED_WORKTREE_ROOT\" },\n" +
                    "  { \"label\": \"Veyra: check\", \"command\": \"veyra\", \"args\": [\"check\"], \"cwd\": \"$ZED_WORKTREE_ROOT\" },\n" +
                    "  { \"label\": \"Veyra: format\", \"command\": \"veyra\", \"args\": [\"format\"], \"cwd\": \"$ZED_WORKTREE_ROOT\" }\n" +
                    "]\n");
                output.WriteLine($"Configured Zed support in {zed}");
                output.WriteLine("  settings.json: Veyra file types and indentation");
                output.WriteLine("  tasks.json: build, run, check and format tasks");
                return 0;
            }
            default:
                error.WriteLine($"error VEY5103: Unsupported editor '{editor}'. Use 'vscode' or 'zed'.");
                return 1;
        }
    }
}
