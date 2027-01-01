using System.Text.Json;

namespace Veyra.Cli;

/// <summary>One package returned by the NuGet search service.</summary>
public sealed class PackageSearchResult
{
    public string Id { get; init; } = "";
    public string Version { get; init; } = "";
    public string Description { get; init; } = "";
    public string? ProjectUrl { get; init; }
    public long TotalDownloads { get; init; }
}

/// <summary>
/// Package discovery for <c>veyra search</c>. Queries the public NuGet search service and never
/// claims a first-party Veyra registry: Veyra 1.2 has no package publishing endpoint.
/// </summary>
public static class PackageSearch
{
    public const string DefaultSearchEndpoint = "https://azuresearch-usnc.nuget.org/query";
    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Veyra-CLI/1.2");
        return client;
    }

    public static string BuildQueryUri(string query, int take, string? endpoint = null)
    {
        var root = string.IsNullOrWhiteSpace(endpoint) ? DefaultSearchEndpoint : endpoint!;
        var separator = root.Contains('?') ? "&" : "?";
        return $"{root}{separator}q={Uri.EscapeDataString(query)}&skip=0&take={take}&prerelease=false&semVerLevel=2.0.0";
    }

    public static IReadOnlyList<PackageSearchResult> Search(string query, int take, out string? error, string? endpoint = null)
    {
        error = null;
        try
        {
            var uri = BuildQueryUri(query, take, endpoint);
            using var response = Http.GetAsync(uri).GetAwaiter().GetResult();
            if (!response.IsSuccessStatusCode)
            {
                error = $"the NuGet search service returned HTTP {(int)response.StatusCode} ({response.ReasonPhrase}).";
                return Array.Empty<PackageSearchResult>();
            }
            var json = response.Content.ReadAsStringAsync().GetAwaiter().GetResult();
            using var document = JsonDocument.Parse(json);
            if (!document.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
            {
                error = "the NuGet search response did not contain a 'data' array.";
                return Array.Empty<PackageSearchResult>();
            }
            var results = new List<PackageSearchResult>();
            foreach (var item in data.EnumerateArray())
            {
                if (results.Count >= take) break;
                var id = item.TryGetProperty("id", out var idEl) ? idEl.GetString() ?? "" : "";
                if (id.Length == 0) continue;
                var version = item.TryGetProperty("version", out var versionEl) ? versionEl.GetString() ?? "" : "";
                var description = item.TryGetProperty("description", out var descEl) ? descEl.GetString() ?? "" : "";
                var projectUrl = item.TryGetProperty("projectUrl", out var urlEl) && urlEl.ValueKind == JsonValueKind.String ? urlEl.GetString() : null;
                long downloads = 0;
                if (item.TryGetProperty("totalDownloads", out var downloadsEl) && downloadsEl.TryGetInt64(out var parsed)) downloads = parsed;
                results.Add(new PackageSearchResult
                {
                    Id = id,
                    Version = version,
                    Description = description,
                    ProjectUrl = projectUrl,
                    TotalDownloads = downloads,
                });
            }
            return results;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException)
        {
            error = ex.Message;
            return Array.Empty<PackageSearchResult>();
        }
    }
}
