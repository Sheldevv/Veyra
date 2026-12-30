using System.Diagnostics;
using System.Text.Json;
using Veyra.Cli;
using Xunit;

namespace Veyra.Integration.Tests;

public class CliCommandTests
{
    private sealed record CliOutcome(int ExitCode, string Out, string Err);

    private static CliOutcome Cli(params string[] args)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var exitCode = Veyra.Cli.Program.Run(args, stdout, stderr);
        return new CliOutcome(exitCode, stdout.ToString().Replace("\r\n", "\n"), stderr.ToString().Replace("\r\n", "\n"));
    }

    private static string NewTempDirectory(string prefix)
    {
        var directory = Path.Combine(Path.GetTempPath(), prefix + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }

    private static string BuildAndRunProject(string projectDirectory, string assemblyName)
    {
        var host = DotNetManager.ResolveDotNetHost(projectDirectory);
        var startInfo = new ProcessStartInfo(host)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = projectDirectory,
        };
        startInfo.ArgumentList.Add(Path.Combine(projectDirectory, "build", "debug", assemblyName + ".dll"));
        using var process = Process.Start(startInfo)!;
        var stdout = process.StandardOutput.ReadToEnd();
        var stderr = process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, stderr);
        return stdout.Replace("\r\n", "\n").TrimEnd('\n');
    }

    [Fact]
    public void NewCheckBuildTranspileFormatCleanFlow()
    {
        var root = NewTempDirectory("veyra-cli-new-");
        var originalHome = Environment.GetEnvironmentVariable("VEYRA_HOME");
        var originalCwd = Directory.GetCurrentDirectory();
        try
        {
            Environment.SetEnvironmentVariable("VEYRA_HOME", Path.Combine(root, "home"));
            Directory.SetCurrentDirectory(root);
            var created = Cli("new", "demo");
            Assert.Equal(0, created.ExitCode);
            Assert.True(File.Exists(Path.Combine(root, "demo", "veyra.toml")));
            Assert.True(File.Exists(Path.Combine(root, "demo", "src", "main.vey")));
            Assert.True(File.Exists(Path.Combine(root, "demo", ".gitignore")));

            Directory.SetCurrentDirectory(Path.Combine(root, "demo"));
            Assert.Equal(0, Cli("check").ExitCode);
            var build = Cli("build");
            Assert.Equal(0, build.ExitCode);
            Assert.True(File.Exists(Path.Combine(root, "demo", "build", "debug", "demo.dll")));
            Assert.Equal("Hello, Veyra!", BuildAndRunProject(Path.Combine(root, "demo"), "demo"));

            var transpile = Cli("transpile", "-o", "gen");
            Assert.Equal(0, transpile.ExitCode);
            Assert.Contains("__VeyraProgram", File.ReadAllText(Path.Combine(root, "demo", "gen", "demo.cs")));

            File.WriteAllText(Path.Combine(root, "demo", "src", "main.vey"), "fn main() {\n  x=1\n  if x>0 {\nprint(\"yes\")\n  }\n}\n\nmain()\n");
            var checkFormat = Cli("format", "--check");
            Assert.Equal(1, checkFormat.ExitCode);
            Assert.Contains("would reformat", checkFormat.Out);
            Assert.Equal(0, Cli("format").ExitCode);
            Assert.Equal(0, Cli("format", "--check").ExitCode);
            var formatted = File.ReadAllText(Path.Combine(root, "demo", "src", "main.vey"));
            Assert.Contains("\n        print(\"yes\")\n", formatted);

            Assert.Equal(0, Cli("clean").ExitCode);
            Assert.False(Directory.Exists(Path.Combine(root, "demo", "build")));

            var initDir = Path.Combine(root, "fresh");
            Directory.CreateDirectory(initDir);
            Directory.SetCurrentDirectory(initDir);
            Assert.Equal(0, Cli("init", "--profile", "Python").ExitCode);
            Assert.Contains("profile = \"Python\"", File.ReadAllText(Path.Combine(initDir, "veyra.toml")));
            Assert.Contains("def main():", File.ReadAllText(Path.Combine(initDir, "src", "main.vey")));
            Assert.Equal(1, Cli("init").ExitCode);
        }
        finally
        {
            Directory.SetCurrentDirectory(originalCwd);
            Environment.SetEnvironmentVariable("VEYRA_HOME", originalHome);
            try { Directory.Delete(root, recursive: true); } catch { /* best effort */ }
        }
    }

    [Fact]
    public void ProfileInstallAndCreateDoNotChangeActiveProfileUntilUse()
    {
        var root = NewTempDirectory("veyra-cli-profile-");
        var originalHome = Environment.GetEnvironmentVariable("VEYRA_HOME");
        var originalCwd = Directory.GetCurrentDirectory();
        try
        {
            Environment.SetEnvironmentVariable("VEYRA_HOME", Path.Combine(root, "home"));
            Directory.SetCurrentDirectory(root);
            Assert.Equal(0, Cli("new", "profapp").ExitCode);
            var project = Path.Combine(root, "profapp");
            Directory.SetCurrentDirectory(project);

            var create = Cli("profile", "create", "MyLang", "--extends", "Python");
            Assert.Equal(0, create.ExitCode);
            Assert.True(File.Exists(Path.Combine(project, "profiles", "MyLang.langdef")));
            Assert.Contains("profile = \"Default\"", File.ReadAllText(Path.Combine(project, "veyra.toml")));

            var install = Cli("profile", "install", "Lua");
            Assert.Equal(0, install.ExitCode);
            Assert.True(File.Exists(Path.Combine(project, "profiles", "lua.langdef")));
            Assert.Contains("profile = \"Default\"", File.ReadAllText(Path.Combine(project, "veyra.toml")));

            var forbidden = Cli("profile", "install", "Default");
            Assert.Equal(1, forbidden.ExitCode);
            Assert.Contains("VEY4211", forbidden.Err);

            var list = Cli("profile", "list");
            Assert.Equal(0, list.ExitCode);
            Assert.Contains("Default", list.Out);
            Assert.Contains("Python", list.Out);
            Assert.Contains("Lua", list.Out);
            Assert.Contains("MyLang", list.Out);

            Assert.Equal(0, Cli("profile", "use", "MyLang").ExitCode);
            Assert.Contains("profile = \"MyLang\"", File.ReadAllText(Path.Combine(project, "veyra.toml")));

            File.WriteAllText(Path.Combine(project, "src", "main.vey"), "def main():\n    print(\"Custom profile!\")\n\nmain()\n");
            var check = Cli("check");
            Assert.True(check.ExitCode == 0, check.Err);
            var build = Cli("build");
            Assert.True(build.ExitCode == 0, build.Err);
            Assert.Equal("Custom profile!", BuildAndRunProject(project, "profapp"));

            Assert.Equal(0, Cli("profile", "use", "Default").ExitCode);
            var unknown = Cli("profile", "use", "NoSuchProfile");
            Assert.Equal(1, unknown.ExitCode);
            Assert.Contains("VEY4200", unknown.Err);
        }
        finally
        {
            Directory.SetCurrentDirectory(originalCwd);
            Environment.SetEnvironmentVariable("VEYRA_HOME", originalHome);
            try { Directory.Delete(root, recursive: true); } catch { /* best effort */ }
        }
    }

    [Fact]
    public void SetupWritesEditorConfiguration()
    {
        var root = NewTempDirectory("veyra-cli-setup-");
        var originalCwd = Directory.GetCurrentDirectory();
        try
        {
            Directory.SetCurrentDirectory(root);
            var vscode = Cli("setup", "vscode");
            Assert.Equal(0, vscode.ExitCode);
            Assert.Contains("*.vey", File.ReadAllText(Path.Combine(root, ".vscode", "settings.json")));
            Assert.Contains("veyra build", File.ReadAllText(Path.Combine(root, ".vscode", "tasks.json")));
            var zed = Cli("setup", "zed");
            Assert.Equal(0, zed.ExitCode);
            Assert.Contains("Veyra", File.ReadAllText(Path.Combine(root, ".zed", "settings.json")));
            Assert.Contains("veyra", File.ReadAllText(Path.Combine(root, ".zed", "tasks.json")));
            var invalid = Cli("setup", "notepad");
            Assert.Equal(1, invalid.ExitCode);
            Assert.Contains("VEY5103", invalid.Err);
        }
        finally
        {
            Directory.SetCurrentDirectory(originalCwd);
            try { Directory.Delete(root, recursive: true); } catch { /* best effort */ }
        }
    }

    [Fact]
    public void DotNetManagerRegistersExternalsAndNeverRemovesThem()
    {
        if (!OperatingSystem.IsLinux()) return;
        var root = NewTempDirectory("veyra-cli-dotnet-");
        var originalHome = Environment.GetEnvironmentVariable("VEYRA_HOME");
        var originalCwd = Directory.GetCurrentDirectory();
        try
        {
            Environment.SetEnvironmentVariable("VEYRA_HOME", Path.Combine(root, "home"));
            Directory.SetCurrentDirectory(root);
            Assert.Equal(0, Cli("dotnet", "path", Path.Combine(root, "managed")).ExitCode);
            Assert.Contains(Path.Combine(root, "managed"), Cli("dotnet", "path").Out);

            var fakeSdk = Path.Combine(root, "fake-sdk");
            Directory.CreateDirectory(fakeSdk);
            var fakeHost = Path.Combine(fakeSdk, "dotnet");
            File.WriteAllText(fakeHost, "#!/bin/sh\necho 9.9.9\n");
            File.SetUnixFileMode(fakeHost, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            var bin = Cli("dotnet", "bin", "--folder", fakeSdk);
            Assert.True(bin.ExitCode == 0, bin.Err);
            Assert.Contains("external", bin.Out);

            var list = Cli("dotnet", "list");
            Assert.Contains("external", list.Out);
            Assert.Contains("9.9.9", list.Out);

            var info = Cli("dotnet", "info");
            Assert.Equal(0, info.ExitCode);
            Assert.Contains("Registry file", info.Out);

            var use = Cli("dotnet", "use", "9.9");
            Assert.Equal(0, use.ExitCode);
            Assert.Contains("\"version\": \"9.9.9\"", File.ReadAllText(Path.Combine(root, "global.json")));

            var remove = Cli("dotnet", "remove");
            Assert.Equal(0, remove.ExitCode);
            Assert.Contains("Skipped external", remove.Out);
            Assert.True(Directory.Exists(fakeSdk));
            Assert.Contains("9.9.9", Cli("dotnet", "list").Out);

            var detect = Cli("dotnet", "detect");
            Assert.Equal(0, detect.ExitCode);
            Assert.Contains("Detected .NET SDK", detect.Out);
        }
        finally
        {
            Directory.SetCurrentDirectory(originalCwd);
            Environment.SetEnvironmentVariable("VEYRA_HOME", originalHome);
            try { Directory.Delete(root, recursive: true); } catch { /* best effort */ }
        }
    }

    [Fact]
    public void PackageAddRestoreAndRemoveUpdateManifestAndLock()
    {
        var root = NewTempDirectory("veyra-cli-pkg-");
        var originalHome = Environment.GetEnvironmentVariable("VEYRA_HOME");
        var originalCwd = Directory.GetCurrentDirectory();
        try
        {
            Environment.SetEnvironmentVariable("VEYRA_HOME", Path.Combine(root, "home"));
            var project = Path.Combine(root, "pkgapp");
            Directory.CreateDirectory(Path.Combine(project, "src"));
            var packageDirectory = Path.Combine(project, "pkgsrc", "Sample.Pkg", "1.0.0");
            Directory.CreateDirectory(packageDirectory);
            File.WriteAllBytes(Path.Combine(packageDirectory, "Sample.Pkg.dll"), new byte[] { 0x4D, 0x5A });
            File.WriteAllText(Path.Combine(project, "src", "main.vey"), "print(1)");
            File.WriteAllText(Path.Combine(project, "veyra.toml"),
                "[project]\nname = \"pkgapp\"\nversion = \"0.1.0\"\nentry = \"src/main.vey\"\n\n[language]\nprofile = \"Default\"\n\n[build]\ntarget = \"executable\"\nconfiguration = \"Debug\"\nsources = [\"src\"]\n\n[packages]\nlocal = \"pkgsrc\"\n");
            Directory.SetCurrentDirectory(project);

            var add = Cli("add", "Sample.Pkg@1.0.0");
            Assert.True(add.ExitCode == 0, add.Err);
            Assert.Contains("Added Sample.Pkg 1.0.0", add.Out);
            Assert.Contains("Sample.Pkg", File.ReadAllText(Path.Combine(project, "veyra.toml")));
            var lockJson = File.ReadAllText(Path.Combine(project, "veyra.lock.json"));
            using (var document = JsonDocument.Parse(lockJson))
            {
                Assert.Equal("1.0.0", document.RootElement.GetProperty("packages").GetProperty("Sample.Pkg").GetProperty("version").GetString());
            }
            Assert.True(File.Exists(Path.Combine(project, "packages", "sample.pkg", "1.0.0", "Sample.Pkg.dll")));

            Directory.Delete(Path.Combine(project, "packages"), recursive: true);
            var restore = Cli("restore");
            Assert.True(restore.ExitCode == 0, restore.Err);
            Assert.True(File.Exists(Path.Combine(project, "packages", "sample.pkg", "1.0.0", "Sample.Pkg.dll")));

            var missing = Cli("remove", "NoSuchPackage");
            Assert.Equal(1, missing.ExitCode);
            Assert.Contains("VEY5421", missing.Err);

            var remove = Cli("remove", "Sample.Pkg");
            Assert.True(remove.ExitCode == 0, remove.Err);
            Assert.DoesNotContain("Sample.Pkg", File.ReadAllText(Path.Combine(project, "veyra.toml")));
            Assert.DoesNotContain("Sample.Pkg", File.ReadAllText(Path.Combine(project, "veyra.lock.json")));
        }
        finally
        {
            Directory.SetCurrentDirectory(originalCwd);
            Environment.SetEnvironmentVariable("VEYRA_HOME", originalHome);
            try { Directory.Delete(root, recursive: true); } catch { /* best effort */ }
        }
    }

    [Fact]
    public void CheckReportsDiagnosticsWithSourceLocation()
    {
        var root = NewTempDirectory("veyra-cli-diag-");
        var originalCwd = Directory.GetCurrentDirectory();
        try
        {
            Directory.SetCurrentDirectory(root);
            var file = Path.Combine(root, "bad.vey");
            File.WriteAllText(file, "x: int = \"wrong\"\nprint(unknown)\n");
            var check = Cli("check", file);
            Assert.Equal(1, check.ExitCode);
            Assert.Contains("bad.vey(1,", check.Err);
            Assert.Contains("error VEY", check.Err);
            var run = Cli("run", file);
            Assert.Equal(1, run.ExitCode);
            Assert.Contains("VEYR001", run.Err);
        }
        finally
        {
            Directory.SetCurrentDirectory(originalCwd);
            try { Directory.Delete(root, recursive: true); } catch { /* best effort */ }
        }
    }

    [Fact]
    public void FormatPreservesMultilineStringsAndInterpolatedBraces()
    {
        var root = NewTempDirectory("veyra-cli-format-ml-");
        var originalCwd = Directory.GetCurrentDirectory();
        try
        {
            Directory.SetCurrentDirectory(root);
            var file = Path.Combine(root, "main.vey");
            var source = "fn main() {\n  msg = \"\"\"\n  line with { brace\n    indented\n  \"\"\"\n  print(`value ${msg} and {literal}`)\n  if true {\nprint(msg)\n  }\n}\n\nmain()\n";
            File.WriteAllText(file, source);
            var format = Cli("format", file);
            Assert.True(format.ExitCode == 0, format.Err);
            var formatted = File.ReadAllText(file);
            Assert.Contains("    msg = \"\"\"\n  line with { brace\n    indented\n  \"\"\"\n", formatted);
            Assert.Contains("    print(`value ${msg} and {literal}`)\n", formatted);
            Assert.Contains("        print(msg)\n", formatted);
            Assert.Contains("\n}\n\nmain()\n", formatted);
            Assert.Equal(0, Cli("format", "--check", file).ExitCode);
            var check = Cli("check", file);
            Assert.True(check.ExitCode == 0, check.Err);
        }
        finally
        {
            Directory.SetCurrentDirectory(originalCwd);
            try { Directory.Delete(root, recursive: true); } catch { /* best effort */ }
        }
    }

    [Fact]
    public void PackageAddChoosesHighestSemanticVersion()
    {
        var root = NewTempDirectory("veyra-cli-semver-");
        var originalHome = Environment.GetEnvironmentVariable("VEYRA_HOME");
        var originalCwd = Directory.GetCurrentDirectory();
        try
        {
            Environment.SetEnvironmentVariable("VEYRA_HOME", Path.Combine(root, "home"));
            var project = Path.Combine(root, "pkgapp");
            Directory.CreateDirectory(Path.Combine(project, "src"));
            foreach (var version in new[] { "9.0.0", "10.0.0" })
            {
                var directory = Path.Combine(project, "pkgsrc", "Sample.Lib", version);
                Directory.CreateDirectory(directory);
                File.WriteAllBytes(Path.Combine(directory, "Sample.Lib.dll"), new byte[] { 0x4D, 0x5A });
            }
            File.WriteAllText(Path.Combine(project, "src", "main.vey"), "print(1)");
            File.WriteAllText(Path.Combine(project, "veyra.toml"),
                "[project]\nname = \"pkgapp\"\nversion = \"0.1.0\"\nentry = \"src/main.vey\"\n\n[language]\nprofile = \"Default\"\n\n[build]\ntarget = \"executable\"\nconfiguration = \"Debug\"\nsources = [\"src\"]\n\n[packages]\nlocal = \"pkgsrc\"\n");
            Directory.SetCurrentDirectory(project);
            var add = Cli("add", "Sample.Lib");
            Assert.True(add.ExitCode == 0, add.Err);
            using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(project, "veyra.lock.json")));
            Assert.Equal("10.0.0", document.RootElement.GetProperty("packages").GetProperty("Sample.Lib").GetProperty("version").GetString());
            Assert.True(File.Exists(Path.Combine(project, "packages", "sample.lib", "10.0.0", "Sample.Lib.dll")));
        }
        finally
        {
            Directory.SetCurrentDirectory(originalCwd);
            Environment.SetEnvironmentVariable("VEYRA_HOME", originalHome);
            try { Directory.Delete(root, recursive: true); } catch { /* best effort */ }
        }
    }
}
