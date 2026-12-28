using System.Net.Http;
using System.Text.Json;

namespace HighPop.Services;

/// <summary>A published RogueRust release that HighPop can verify and therefore install.</summary>
public sealed record RogueRustRelease(
    string Version,
    string DownloadUrl,
    string Sha256,
    DateTime PublishedUtc,
    bool Prerelease)
{
    public string DisplayText =>
        $"{Version} · {PublishedUtc:yyyy-MM-dd}{(Prerelease ? " · pre-release" : string.Empty)}";

    public override string ToString() => DisplayText;
}

public sealed partial class ModManagerService
{
    internal const string RogueRustReleasesUrl =
        "https://api.github.com/repos/RogueAssassin/Oxide.Ext.RogueRust/releases?per_page=30";
    private const string RogueRustAssetName = "Oxide.Ext.RogueRust.dll";

    /// <summary>
    /// Published releases, newest first. A release is only listed when its DLL is served from the
    /// repository's release downloads and GitHub published a SHA-256 digest for it.
    /// </summary>
    internal static IReadOnlyList<RogueRustRelease> ParseRogueRustReleases(string json)
    {
        using var document = JsonDocument.Parse(json);
        var releases = new List<RogueRustRelease>();
        foreach (var release in document.RootElement.EnumerateArray())
        {
            if (release.TryGetProperty("draft", out var draft) && draft.GetBoolean()) continue;
            var version = release.GetProperty("tag_name").GetString()?.TrimStart('v', 'V');
            if (string.IsNullOrWhiteSpace(version)) continue;

            foreach (var asset in release.GetProperty("assets").EnumerateArray())
            {
                if (asset.GetProperty("name").GetString() != RogueRustAssetName) continue;
                var url = asset.GetProperty("browser_download_url").GetString();
                var digest = asset.TryGetProperty("digest", out var d) ? d.GetString() : null;
                if (!IsTrustedRogueRustDownloadUrl(url)
                    || digest is null || !digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
                    continue;
                var sha = digest[7..];
                if (sha.Length != 64 || !sha.All(char.IsAsciiHexDigit)) continue;

                releases.Add(new(
                    version,
                    url!,
                    sha.ToLowerInvariant(),
                    release.TryGetProperty("published_at", out var p) && p.TryGetDateTime(out var at) ? at : DateTime.MinValue,
                    release.TryGetProperty("prerelease", out var pre) && pre.GetBoolean()));
            }
        }
        return releases.OrderByDescending(r => r.PublishedUtc).ToList();
    }

    /// <summary>True when <paramref name="version"/> is older than the installed one. Build suffixes are ignored.</summary>
    public static bool IsRogueRustDowngrade(string version, string? installed)
    {
        static Version? Parse(string? value) =>
            System.Version.TryParse(value?.TrimStart('v', 'V').Split('+', '-', ' ')[0], out var v)
                ? new Version(v.Major, v.Minor, Math.Max(v.Build, 0))
                : null;
        return Parse(version) is { } target && Parse(installed) is { } current && target < current;
    }

    public async Task<IReadOnlyList<RogueRustRelease>> ListRogueRustReleasesAsync() =>
        ParseRogueRustReleases(await GetStringAsync(RogueRustReleasesUrl));

    /// <summary>Installs one chosen release with the same verification, staging and rollback as a channel install.</summary>
    public async Task<string> InstallRogueRustReleaseAsync(
        string installPath,
        RogueRustRelease release,
        IProgress<(int pct, string msg)>? progress = null)
    {
        EnsureRustInstalled(installPath);
        var targets = GetRogueRustInstallTargets(installPath);
        if (targets.Count == 0)
            throw new InvalidOperationException(RogueRustNoTargetMessage(installPath));
        if (!IsTrustedRogueRustDownloadUrl(release.DownloadUrl))
            throw new InvalidDataException("The RogueRust release contains an untrusted download URL.");

        Report(progress, 20, $"Downloading RogueRust {release.Version}...");
        var bytes = await Http.GetByteArrayAsync(release.DownloadUrl);
        await InstallVerifiedRogueRustFilesAsync(targets, bytes, release.Sha256, progress);
        Report(progress, 100,
            $"RogueRust {release.Version} installed for {string.Join(" and ", targets.Select(t => t.Framework))}. Restart Rust to load it.");
        return release.Version;
    }

    private static async Task<string> GetStringAsync(string url)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.UserAgent.ParseAdd($"HighPop-Rust-Manager/{AppInfo.Version}");
        using var response = await Http.SendAsync(request);
        if (response.StatusCode is System.Net.HttpStatusCode.Forbidden or System.Net.HttpStatusCode.TooManyRequests)
            throw new InvalidOperationException(
                "GitHub's API limit for this network was reached (60 requests per hour). Try again later.");
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStringAsync();
    }
}
