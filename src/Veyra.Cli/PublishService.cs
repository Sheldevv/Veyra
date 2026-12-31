namespace Veyra.Cli;

/// <summary>Result of publishing one runtime target.</summary>
public sealed record PublishAttempt(string Runtime, bool Success, string? OutputPath);

/// <summary>
/// Runs a publish batch for one or more runtime identifiers. Each target runs independently,
/// failures do not stop later targets, and the final summary reports every result.
/// </summary>
public static class PublishService
{
    public static readonly string[] AllRuntimes = SdkBuild.AllRuntimes;

    public static bool IsAll(string? runtime) => string.Equals(runtime, "all", StringComparison.OrdinalIgnoreCase);

    public static string StagingDirectory(string projectDirectory, string assemblyName, string? runtime, bool singleFile, bool aot)
    {
        var variant = (singleFile ? "-single" : "") + (aot ? "-aot" : "");
        return Path.Combine(projectDirectory, "obj", "publish", assemblyName, "Release", (runtime ?? "portable") + variant);
    }

    public static int RunBatch(IReadOnlyList<string> runtimes, Func<string, PublishAttempt> publishOne, TextWriter output)
    {
        var results = new List<PublishAttempt>();
        for (var index = 0; index < runtimes.Count; index++)
        {
            var runtime = runtimes[index];
            output.WriteLine($"[{index + 1}/{runtimes.Count}] Publishing {runtime}...");
            PublishAttempt attempt;
            try
            {
                attempt = publishOne(runtime);
            }
            catch (Exception ex)
            {
                output.WriteLine($"error VEY5441: Publishing {runtime} failed: {ex.Message}");
                attempt = new PublishAttempt(runtime, false, null);
            }
            results.Add(attempt with { Runtime = runtime });
        }

        output.WriteLine("Publish summary:");
        foreach (var result in results)
        {
            if (result.Success)
                output.WriteLine($"  {result.Runtime}: succeeded -> {result.OutputPath}");
            else
                output.WriteLine($"  {result.Runtime}: FAILED");
        }
        var succeeded = results.Count(r => r.Success);
        var failed = results.Count - succeeded;
        output.WriteLine(failed == 0
            ? $"Published {succeeded} of {results.Count} target(s)."
            : $"Published {succeeded} of {results.Count} target(s); {failed} target(s) failed.");
        return failed == 0 ? 0 : 1;
    }
}
