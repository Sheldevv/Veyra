using System.Reflection;
using System.Text;

namespace Veyra.Runtime;

/// <summary>
/// Runtime access to project assets embedded in the application assembly as <c>veyra.assets/&lt;path&gt;</c>.
/// All methods work in normal builds, publish folders and single-file executables.
/// </summary>
public static class Assets
{
    public const string ResourcePrefix = "veyra.assets/";

    /// <summary>Returns true when an embedded asset with the given relative path exists.</summary>
    public static bool exists(string path)
    {
        var key = NormalizeKey(path);
        using var stream = ApplicationAssembly().GetManifestResourceStream(ResourcePrefix + key);
        return stream is not null;
    }

    /// <summary>
    /// Extracts an embedded asset to a per-build cache directory and returns the full file path.
    /// Use this for APIs that need a file on disk, such as texture or sound loaders.
    /// </summary>
    public static string load(string path)
    {
        var key = NormalizeKey(path);
        var assembly = ApplicationAssembly();
        using var stream = OpenResource(assembly, key);
        var cacheRoot = Environment.GetEnvironmentVariable("VEYRA_ASSET_CACHE");
        var root = string.IsNullOrWhiteSpace(cacheRoot)
            ? Path.Combine(Path.GetTempPath(), "veyra-assets")
            : cacheRoot!;
        var buildId = assembly.ManifestModule.ModuleVersionId.ToString("N");
        var destination = Path.Combine(root, buildId, key.Replace('/', Path.DirectorySeparatorChar));
        if (File.Exists(destination)) return destination;
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        var temporary = destination + "." + Environment.ProcessId.ToString() + ".tmp";
        try
        {
            using (var output = File.Create(temporary))
            {
                stream.CopyTo(output);
            }
            try
            {
                File.Move(temporary, destination, overwrite: false);
            }
            catch (IOException)
            {
                // Another process extracted the same asset at the same time.
                if (!File.Exists(destination)) throw;
                try { File.Delete(temporary); } catch { /* best effort */ }
            }
        }
        catch
        {
            try { if (File.Exists(temporary)) File.Delete(temporary); } catch { /* best effort */ }
            throw;
        }
        return destination;
    }

    /// <summary>Reads an embedded text asset as UTF-8.</summary>
    public static string readText(string path)
    {
        var key = NormalizeKey(path);
        using var stream = OpenResource(ApplicationAssembly(), key);
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    /// <summary>Reads an embedded binary asset into a byte array.</summary>
    public static byte[] readBytes(string path)
    {
        var key = NormalizeKey(path);
        using var stream = OpenResource(ApplicationAssembly(), key);
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }

    private static Assembly ApplicationAssembly() => Assembly.GetEntryAssembly() ?? Assembly.GetExecutingAssembly();

    private static Stream OpenResource(Assembly assembly, string key)
    {
        var stream = assembly.GetManifestResourceStream(ResourcePrefix + key);
        if (stream is null)
            throw new VeyraError($"Asset '{key}' was not found in the embedded assets. Check the [assets] section in veyra.toml and rebuild the application.");
        return stream;
    }

    private static string NormalizeKey(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new VeyraError("Asset path must not be empty.");
        var original = path;
        var key = path.Replace('\\', '/').Trim();
        if (key.StartsWith("/", StringComparison.Ordinal) || key.Contains(':'))
            throw new VeyraError($"Asset path '{original}' must be relative to the asset root.");
        while (key.StartsWith("./", StringComparison.Ordinal)) key = key[2..];
        var parts = key.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0 || parts.Any(p => p == "." || p == ".."))
            throw new VeyraError($"Asset path '{original}' must be a relative path without '.' or '..' segments.");
        return string.Join('/', parts);
    }
}
