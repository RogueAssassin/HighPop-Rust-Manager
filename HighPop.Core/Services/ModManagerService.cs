using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using HighPop.Games;

namespace HighPop.Services;

public sealed class InstalledModPlugin
{
    public string Name { get; init; } = string.Empty;
    public string Framework { get; init; } = string.Empty;
    public string FileName { get; init; } = string.Empty;
    public string FullPath { get; init; } = string.Empty;
    public bool IsEnabled { get; init; }
    public DateTime LastModified { get; init; }
    /// <summary>Version from the plugin's [Info] attribute; null when it has none (for example a .dll).</summary>
    public string? Version { get; init; }
    public string VersionText => string.IsNullOrEmpty(Version) ? string.Empty : $"v{Version}";
    public string StateText => IsEnabled ? "Enabled" : "Disabled";
}

public sealed record RogueRustInstallTarget(string Framework, string Directory)
{
    public string DllPath => Path.Combine(Directory, "Oxide.Ext.RogueRust.dll");
}

public sealed record ModFrameworkPaths(
    string Framework,
    string RootDirectory,
    string PluginDirectory,
    string ConfigDirectory,
    string ExtensionDirectory);

/// <summary>Installs and manages the two supported Rust server frameworks: Oxide/uMod and Carbon.</summary>
public sealed class ModManagerService
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(5) };
    // Both frameworks are installed from their GitHub releases, where GitHub publishes a SHA-256
    // digest for every asset. uMod's public Rust download redirects to the same Oxide.Rust.zip.
    internal const string OxideReleaseRepo   = "OxideMod/Oxide.Rust";
    internal const string OxideWindowsAsset  = "Oxide.Rust.zip";
    internal const string OxideLinuxAsset    = "Oxide.Rust-linux.zip";
    /// <summary>The Oxide archive GitHub publishes for this OS (same layout, same SHA-256 check).</summary>
    internal static string OxideAsset => OperatingSystem.IsWindows() ? OxideWindowsAsset : OxideLinuxAsset;
    internal const string CarbonReleaseRepo  = "CarbonCommunity/Carbon";
    internal const string CarbonWindowsAsset = "Carbon.Windows.Release.zip";
    internal const string CarbonFerriteWindowsAsset = "Carbon.Windows.Release.Ferrite.zip";
    private const long MaxFrameworkArchiveBytes = 200L * 1024 * 1024;
    internal const string RogueRustStableManifestUrl =
        "https://raw.githubusercontent.com/RogueAssassin/Oxide.Ext.RogueRust/main/update-manifest.json";
    internal const string RogueRustTestingManifestUrl =
        "https://raw.githubusercontent.com/RogueAssassin/Oxide.Ext.RogueRust/main/update-manifest-testing.json";

    public async Task InstallOxideAsync(
        IGamePlugin plugin,
        string installPath,
        IProgress<(int pct, string msg)>? progress = null)
    {
        if (!plugin.GameId.Equals("rust", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("HighPop only installs Oxide for Rust.");
        EnsureRustInstalled(installPath);
        if (IsFerriteInstall(installPath))
        {
            await InstallFerriteOxideAsync(installPath, progress);
            return;
        }

        Report(progress, 0, "Resolving the latest public Oxide/uMod build for Rust...");
        var (asset, bytes) = await DownloadVerifiedReleaseAssetAsync(
            OxideReleaseRepo, OxideAsset, progress, 10);
        Report(progress, 55, $"SHA-256 verified for {asset.Name} ({asset.Release}).");
        ValidateOxideArchive(bytes);
        await ExtractArchiveAsync(bytes, installPath, "oxide", progress);
        var installedVersion = GetInstalledOxideVersion(installPath)
            ?? throw new InvalidDataException("Oxide extraction completed but Oxide.Rust.dll was not installed.");
        Report(progress, 100,
            $"Oxide/uMod Rust {installedVersion} installed and verified. Restart Rust to load it.");
    }

    /// <summary>One GitHub release asset with the SHA-256 digest GitHub published for it.</summary>
    internal sealed record VerifiedReleaseAsset(string Release, string Name, string DownloadUrl, string Sha256, long Size);

    /// <summary>
    /// Picks <paramref name="assetName"/> from a GitHub "latest release" response. The asset must be
    /// served from that repository's release downloads on github.com and must carry a SHA-256
    /// digest; otherwise nothing is installed.
    /// </summary>
    internal static VerifiedReleaseAsset ParseLatestReleaseAsset(string releaseJson, string repo, string assetName)
    {
        using var document = JsonDocument.Parse(releaseJson);
        var root = document.RootElement;
        var release = root.TryGetProperty("name", out var nameElement) && nameElement.GetString() is { Length: > 0 } name
            ? name
            : root.TryGetProperty("tag_name", out var tag) ? tag.GetString() ?? "latest" : "latest";

        foreach (var item in root.GetProperty("assets").EnumerateArray())
        {
            if (!string.Equals(item.GetProperty("name").GetString(), assetName, StringComparison.OrdinalIgnoreCase))
                continue;

            var url = item.GetProperty("browser_download_url").GetString();
            if (!IsTrustedReleaseDownloadUrl(url, repo, assetName))
                throw new InvalidDataException($"The {repo} release lists {assetName} at an untrusted address; nothing was installed.");

            var digest = item.TryGetProperty("digest", out var digestElement) ? digestElement.GetString() : null;
            var sha256 = digest is not null && digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)
                ? digest[7..]
                : null;
            if (sha256 is not { Length: 64 } || !sha256.All(char.IsAsciiHexDigit))
                throw new InvalidDataException(
                    $"GitHub did not publish a SHA-256 digest for {assetName}, so HighPop will not install it unverified.");

            var size = item.TryGetProperty("size", out var sizeElement) ? sizeElement.GetInt64() : 0;
            if (size <= 0 || size > MaxFrameworkArchiveBytes)
                throw new InvalidDataException($"{assetName} has an unexpected size ({size} bytes); nothing was installed.");

            return new VerifiedReleaseAsset(release, assetName, url!, sha256.ToLowerInvariant(), size);
        }
        throw new InvalidOperationException($"The latest {repo} release has no {assetName}.");
    }

    internal static bool IsTrustedReleaseDownloadUrl(string? value, string repo, string assetName) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri)
        && uri.Scheme == Uri.UriSchemeHttps
        && uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase)
        && uri.AbsolutePath.StartsWith($"/{repo}/releases/download/", StringComparison.OrdinalIgnoreCase)
        && uri.AbsolutePath.EndsWith($"/{assetName}", StringComparison.OrdinalIgnoreCase);

    /// <summary>Throws unless the downloaded bytes are exactly the published asset.</summary>
    internal static void VerifyReleaseAsset(byte[] bytes, VerifiedReleaseAsset asset)
    {
        if (bytes.LongLength != asset.Size)
            throw new InvalidDataException(
                $"{asset.Name} downloaded as {bytes.LongLength} bytes but GitHub lists {asset.Size}; nothing was installed.");
        var actual = Convert.ToHexString(SHA256.HashData(bytes));
        if (!actual.Equals(asset.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(
                $"{asset.Name} failed SHA-256 verification (expected {asset.Sha256}, got {actual.ToLowerInvariant()}); nothing was installed.");
    }

    private static async Task<(VerifiedReleaseAsset Asset, byte[] Bytes)> DownloadVerifiedReleaseAssetAsync(
        string repo, string assetName, IProgress<(int pct, string msg)>? progress, int progressPct, string? tag = null)
    {
        var release = tag == null ? "latest" : $"tags/{tag}";
        using var request = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{repo}/releases/{release}");
        request.Headers.UserAgent.ParseAdd($"HighPop-Rust-Manager/{AppInfo.Version}");
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var response = await Http.SendAsync(request);
        if (response.StatusCode is System.Net.HttpStatusCode.Forbidden or System.Net.HttpStatusCode.TooManyRequests)
            throw new InvalidOperationException(
                "GitHub's API limit for this network was reached (60 requests per hour). Try again later.");
        response.EnsureSuccessStatusCode();
        var asset = ParseLatestReleaseAsset(await response.Content.ReadAsStringAsync(), repo, assetName);

        Report(progress, progressPct, $"Downloading {asset.Name} ({asset.Release})...");
        using var download = new HttpRequestMessage(HttpMethod.Get, asset.DownloadUrl);
        download.Headers.UserAgent.ParseAdd($"HighPop-Rust-Manager/{AppInfo.Version}");
        using var downloadResponse = await Http.SendAsync(download, HttpCompletionOption.ResponseHeadersRead);
        downloadResponse.EnsureSuccessStatusCode();
        if (downloadResponse.Content.Headers.ContentLength is long length && length != asset.Size)
            throw new InvalidDataException(
                $"{asset.Name} is {length} bytes on the server but GitHub lists {asset.Size}; nothing was installed.");
        var bytes = await downloadResponse.Content.ReadAsByteArrayAsync();
        VerifyReleaseAsset(bytes, asset);
        return (asset, bytes);
    }

    internal static void ValidateOxideArchive(byte[] bytes)
    {
        try
        {
            using var archive = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
            var paths = archive.Entries
                .Select(entry => entry.FullName.Replace('\\', '/'))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (!paths.Contains("RustDedicated_Data/Managed/Oxide.Core.dll")
                || !paths.Contains("RustDedicated_Data/Managed/Oxide.Rust.dll"))
                throw new InvalidDataException(
                    "The downloaded Oxide archive is missing its required Windows framework assemblies.");
        }
        catch (InvalidDataException) { throw; }
        catch (Exception ex) when (ex is IOException or NotSupportedException)
        {
            throw new InvalidDataException("The downloaded Oxide Windows archive is invalid.", ex);
        }
    }

    public async Task InstallCarbonAsync(
        string installPath,
        IProgress<(int pct, string msg)>? progress = null)
    {
        if (!OperatingSystem.IsWindows())
            throw new InvalidOperationException(
                "Installing Carbon from HighPop is not supported on Linux yet. Download Carbon.Linux.Release.tar.gz from " +
                "https://github.com/CarbonCommunity/Carbon/releases, extract it into the server folder, and HighPop will detect it. " +
                "Oxide can be installed from HighPop on Linux.");
        EnsureRustInstalled(installPath);
        var ferrite = IsFerriteInstall(installPath);
        var tag = ferrite ? CarbonFerriteTag(FerriteBranch(installPath)) : null;
        Report(progress, 0, ferrite ? "Resolving the Carbon Ferrite build..." : "Resolving the latest stable Carbon release...");
        var (asset, bytes) = await DownloadVerifiedReleaseAssetAsync(
            CarbonReleaseRepo, ferrite ? CarbonFerriteWindowsAsset : CarbonWindowsAsset, progress, 15, tag);
        Report(progress, 55, $"SHA-256 verified for {asset.Name} ({asset.Release}).");
        if (ferrite) ValidateArchive(bytes, "Carbon Ferrite", "carbon/managed/Carbon.dll", "preload/Carbon.Ferrite.dll");
        else ValidateCarbonArchive(bytes);
        await ExtractArchiveAsync(bytes, installPath, "carbon", progress);
        Report(progress, 100, $"Carbon installed and verified ({asset.Release}). Restart Rust to load the framework.");
    }

    internal static void ValidateCarbonArchive(byte[] bytes)
    {
        try
        {
            using var archive = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
            var paths = archive.Entries
                .Select(entry => entry.FullName.Replace('\\', '/'))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (!paths.Contains("carbon/managed/Carbon.dll") || !paths.Contains("winhttp.dll"))
                throw new InvalidDataException(
                    "The downloaded Carbon archive is missing Carbon.dll or its winhttp.dll loader.");
        }
        catch (InvalidDataException) { throw; }
        catch (Exception ex) when (ex is IOException or NotSupportedException)
        {
            throw new InvalidDataException("The downloaded Carbon Windows archive is invalid.", ex);
        }
    }

    // Ferrite (.NET 11) builds. Carbon publishes them as tagged GitHub pre-releases, one per Rust branch;
    // Oxide publishes them only on downloads.oxidemod.com.
    internal static string CarbonFerriteTag(string? branch) => branch switch
    {
        "new-engine-release" => "rustbeta_release_ferrite_build",
        "new-engine-staging" => "rustbeta_staging_ferrite_build",
        _ => throw new InvalidOperationException(
            $"Carbon has no Ferrite build for the Rust branch '{branch ?? "unknown"}'. Use new-engine-release or " +
            "new-engine-staging, and update the server through HighPop so Steam records the branch."),
    };

    internal static string OxideFerriteUrl(string? branch)
    {
        var channel = branch switch
        {
            "new-engine" => "ferrite",
            "new-engine-release" => "ferrite-release",
            "new-engine-staging" => "ferrite-staging",
            _ => throw new InvalidOperationException(
                $"Oxide has no Ferrite build for the Rust branch '{branch ?? "unknown"}'. Update the server through " +
                "HighPop on a new-engine branch so Steam records it."),
        };
        return $"https://downloads.oxidemod.com/artifacts/Oxide.Rust/{channel}/Oxide.Rust.zip";
    }

    /// <summary>
    /// uMod publishes no SHA-256 for these builds. The download is checked against the length and, when it is
    /// a plain MD5, the ETag the server sends: that catches a damaged file, not a tampered one.
    /// </summary>
    internal static void VerifyOxideFerriteDownload(byte[] bytes, long? length, string? etag)
    {
        if (bytes.LongLength == 0 || bytes.LongLength > MaxFrameworkArchiveBytes || (length is { } expected && expected != bytes.LongLength))
            throw new InvalidDataException("The Oxide Ferrite download is incomplete or has an unexpected size; nothing was installed.");
        var tag = etag?.Trim('"');
        if (tag is { Length: 32 } && tag.All(char.IsAsciiHexDigit)
            && !Convert.ToHexString(MD5.HashData(bytes)).Equals(tag, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The Oxide Ferrite download does not match the server's checksum; nothing was installed.");
    }

    private async Task InstallFerriteOxideAsync(string installPath, IProgress<(int pct, string msg)>? progress)
    {
        if (!OperatingSystem.IsWindows())
            throw new InvalidOperationException("HighPop only installs Oxide Ferrite on Windows. Install it by hand.");
        var url = OxideFerriteUrl(FerriteBranch(installPath));
        Report(progress, 10, "Downloading the Oxide Ferrite build from uMod...");
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.UserAgent.ParseAdd($"HighPop-Rust-Manager/{AppInfo.Version}");
        using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
        response.EnsureSuccessStatusCode();
        var bytes = await response.Content.ReadAsByteArrayAsync();
        VerifyOxideFerriteDownload(bytes, response.Content.Headers.ContentLength, response.Headers.ETag?.Tag);
        ValidateArchive(bytes, "Oxide Ferrite", "oxide/.oxide/Oxide.Core.dll", "oxide/.oxide/Oxide.Rust.dll",
            "preload/Oxide.Rust.Bootstrap.dll");
        await ExtractArchiveAsync(bytes, installPath, "oxide", progress);
        var installedVersion = GetInstalledOxideVersion(installPath)
            ?? throw new InvalidDataException("Oxide extraction completed but Oxide.Rust.dll was not installed.");
        Report(progress, 100, $"Oxide/uMod Rust {installedVersion} installed. Restart Rust to load it.");
    }

    internal static void ValidateArchive(byte[] bytes, string name, params string[] required)
    {
        using var archive = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
        var paths = archive.Entries.Select(entry => entry.FullName.Replace('\\', '/'))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (required.FirstOrDefault(path => !paths.Contains(path)) is { } missing)
            throw new InvalidDataException($"The downloaded {name} archive is missing {missing}.");
    }

    public async Task<string> InstallRogueRustAsync(
        string installPath,
        string channel,
        IProgress<(int pct, string msg)>? progress = null)
    {
        EnsureRustInstalled(installPath);
        EnsureUnityBuild(installPath, "RogueRust");
        var targets = GetRogueRustInstallTargets(installPath);
        if (targets.Count == 0)
            throw new InvalidOperationException("Install Oxide/uMod or Carbon before installing the RogueRust extension.");

        channel = NormalizeRogueRustChannel(channel);
        var (manifest, manifestChannel, effectiveChannel) = await ReadRogueRustManifestAsync(channel, progress);
        channel = effectiveChannel;
        using var manifestDoc = manifest;
        var root = manifestDoc.RootElement;
        var version = root.GetProperty("Version").GetString();
        var downloadUrl = root.GetProperty("DownloadUrl").GetString();
        var expected = root.GetProperty("Sha256").GetString();
        var expectedChannel = channel == "Testing" ? 1 : 0;
        if (string.IsNullOrWhiteSpace(version) || manifestChannel != expectedChannel)
            throw new InvalidDataException($"The RogueRust {channel} manifest is invalid or identifies another channel.");
        if (!IsTrustedRogueRustDownloadUrl(downloadUrl))
            throw new InvalidDataException("The RogueRust manifest contains an untrusted download URL.");

        Report(progress, 20, $"Downloading RogueRust {version} ({channel})...");
        var bytes = await Http.GetByteArrayAsync(downloadUrl!);
        await InstallVerifiedRogueRustFilesAsync(targets, bytes, expected, progress);
        var frameworks = string.Join(" and ", targets.Select(target => target.Framework));
        Report(progress, 100, $"RogueRust {version} ({channel}) installed for {frameworks}. Restart Rust to load it.");
        return version;
    }

    private static async Task<JsonDocument> FetchRogueRustManifestAsync(string url)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.UserAgent.ParseAdd($"HighPop-Rust-Manager/{AppInfo.Version}");
        using var response = await Http.SendAsync(request);
        response.EnsureSuccessStatusCode();
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync());
    }

    private static DateTime ManifestPublished(JsonElement root) =>
        root.TryGetProperty("PublishedUtc", out var p) && p.TryGetDateTime(out var d) ? d : DateTime.MinValue;

    /// <summary>
    /// Reads the manifest for a channel. A Testing manifest older than the Stable one is stale
    /// (testing builds are normally ahead), and installing it would be a downgrade, so Stable is used instead.
    /// </summary>
    private static async Task<(JsonDocument Manifest, int ManifestChannel, string Channel)> ReadRogueRustManifestAsync(
        string channel, IProgress<(int pct, string msg)>? progress)
    {
        Report(progress, 0, $"Resolving the RogueRust {channel} channel...");
        var manifest = await FetchRogueRustManifestAsync(GetRogueRustManifestUrl(channel));
        if (channel != "Testing")
            return (manifest, manifest.RootElement.GetProperty("Channel").GetInt32(), channel);

        JsonDocument? stable = null;
        try { stable = await FetchRogueRustManifestAsync(RogueRustStableManifestUrl); }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or TaskCanceledException) { }

        if (stable != null && ManifestPublished(manifest.RootElement) < ManifestPublished(stable.RootElement))
        {
            manifest.Dispose();
            Report(progress, 5, "The Testing build is older than Stable, so Stable is being installed instead.");
            return (stable, stable.RootElement.GetProperty("Channel").GetInt32(), "Stable");
        }
        stable?.Dispose();
        return (manifest, manifest.RootElement.GetProperty("Channel").GetInt32(), channel);
    }

    internal static string NormalizeRogueRustChannel(string? channel) =>
        channel?.Equals("Testing", StringComparison.OrdinalIgnoreCase) == true
            ? "Testing"
            : "Stable";

    internal static string GetRogueRustManifestUrl(string? channel) =>
        NormalizeRogueRustChannel(channel) == "Testing"
            ? RogueRustTestingManifestUrl
            : RogueRustStableManifestUrl;

    private static bool IsTrustedRogueRustDownloadUrl(string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri)
        && uri.Scheme == Uri.UriSchemeHttps
        && uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase)
        && uri.AbsolutePath.StartsWith(
            "/RogueAssassin/Oxide.Ext.RogueRust/releases/download/",
            StringComparison.OrdinalIgnoreCase)
        && uri.AbsolutePath.EndsWith("/Oxide.Ext.RogueRust.dll", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Stages and verifies every target before replacing anything. If a later replacement fails,
    /// every earlier target is restored to its exact pre-install state.
    /// </summary>
    internal static async Task InstallVerifiedRogueRustFilesAsync(
        IReadOnlyList<RogueRustInstallTarget> targets,
        byte[] bytes,
        string? expectedSha256,
        IProgress<(int pct, string msg)>? progress = null,
        Action<int>? beforeReplaceForTest = null)
    {
        if (targets.Count == 0)
            throw new InvalidOperationException("No RogueRust installation targets were supplied.");

        var actual = Convert.ToHexString(SHA256.HashData(bytes));
        if (string.IsNullOrWhiteSpace(expectedSha256)
            || !actual.Equals(expectedSha256.Trim(), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(
                "RogueRust SHA-256 verification failed; the existing installation was not changed.");

        if (targets.Select(target => Path.GetFullPath(target.DllPath))
            .Distinct(StringComparer.OrdinalIgnoreCase).Count() != targets.Count)
            throw new InvalidOperationException("RogueRust installation targets must be unique.");

        var operationId = $"{DateTime.UtcNow:yyyyMMdd-HHmmss-fff}-{Guid.NewGuid():N}";
        var changes = new List<RogueRustInstallChange>();
        try
        {
            // Complete all fallible directory, staging, and backup work before committing a target.
            foreach (var target in targets)
            {
                Directory.CreateDirectory(target.Directory);
                var destination = target.DllPath;
                var temporary = destination + $".highpop-{operationId}.tmp";
                var backup = File.Exists(destination)
                    ? destination + $".bak-{operationId}"
                    : null;
                var change = new RogueRustInstallChange(target, destination, temporary, backup);
                changes.Add(change);
                await File.WriteAllBytesAsync(temporary, bytes);
                if (backup != null) File.Copy(destination, backup, overwrite: false);
            }

            for (var index = 0; index < changes.Count; index++)
            {
                beforeReplaceForTest?.Invoke(index);
                var change = changes[index];
                File.Move(change.TemporaryPath, change.DestinationPath, overwrite: true);
                change.Committed = true;
                Report(progress, 70 + ((index + 1) * 25 / changes.Count),
                    $"Installed the verified DLL for {change.Target.Framework}.");
            }

            foreach (var change in changes)
                PruneRogueRustBackups(change.DestinationPath, keep: 20);
        }
        catch (Exception installError)
        {
            var rollbackErrors = new List<Exception>();
            foreach (var change in changes.Where(change => change.Committed).Reverse())
            {
                try
                {
                    if (change.BackupPath != null)
                        File.Copy(change.BackupPath, change.DestinationPath, overwrite: true);
                    else if (File.Exists(change.DestinationPath))
                        File.Delete(change.DestinationPath);
                }
                catch (Exception rollbackError)
                {
                    rollbackErrors.Add(rollbackError);
                }
            }

            foreach (var change in changes)
            {
                try { if (File.Exists(change.TemporaryPath)) File.Delete(change.TemporaryPath); }
                catch { }
            }

            if (rollbackErrors.Count > 0)
                throw new AggregateException(
                    "RogueRust installation failed and one or more targets could not be restored.",
                    new[] { installError }.Concat(rollbackErrors));
            throw new InvalidOperationException(
                "RogueRust installation failed; every changed target was restored.", installError);
        }
    }

    private static void PruneRogueRustBackups(string destination, int keep)
    {
        var directory = Path.GetDirectoryName(destination);
        if (directory == null || !Directory.Exists(directory)) return;
        foreach (var old in new DirectoryInfo(directory)
                     .GetFiles(Path.GetFileName(destination) + ".bak-*")
                     .OrderByDescending(file => file.CreationTimeUtc)
                     .Skip(keep))
        {
            try { old.Delete(); } catch { }
        }
    }

    public static string? GetInstalledRogueRustVersion(string installPath)
    {
        var dll = GetRogueRustInstallTargets(installPath)
            .Select(target => target.DllPath)
            .FirstOrDefault(File.Exists);
        if (dll == null)
        {
            // Preserve detection if a framework was removed after RogueRust was installed.
            dll = new[]
            {
                Path.Combine(OxideExtensionDirectory(installPath), "Oxide.Ext.RogueRust.dll"),
                Path.Combine(installPath, "carbon", "extensions", "Oxide.Ext.RogueRust.dll"),
            }.FirstOrDefault(File.Exists);
        }
        if (!File.Exists(dll)) return null;
        try
        {
            var info = FileVersionInfo.GetVersionInfo(dll);
            return info.ProductVersion ?? info.FileVersion ?? "Installed";
        }
        catch { return "Installed"; }
    }

    /// <summary>
    /// Resolves every active framework target. Carbon loads extension DLLs from
    /// carbon/extensions; Oxide/uMod loads compatible extension assemblies from
    /// RustDedicated_Data/Managed. If both frameworks are detected, both copies are
    /// updated so HighPop never silently installs into the wrong loader.
    /// </summary>
    public static List<RogueRustInstallTarget> GetRogueRustInstallTargets(string installPath)
    {
        var targets = new List<RogueRustInstallTarget>();
        if (GetInstalledOxideVersion(installPath) != null)
            targets.Add(new("Oxide/uMod", OxideExtensionDirectory(installPath)));
        if (IsCarbonInstalled(installPath))
            targets.Add(new("Carbon", Path.Combine(installPath, "carbon", "extensions")));
        return targets;
    }

    public static string? GetInstalledOxideVersion(string installPath)
    {
        // Oxide.Core has an independent, slower-moving version (for example 2.0.4143).
        // The Rust extension version tracks current Rust compatibility and is the version
        // published on the uMod Rust download page (for example 2.0.7723).
        // Ferrite Oxide keeps its assemblies in oxide/.oxide. A folder that moved from Unity to Ferrite can
        // still hold the old Unity ones, which the server no longer loads, so only one layout is checked.
        string dll;
        if (IsFerriteInstall(installPath))
        {
            dll = Path.Combine(installPath, "oxide", ".oxide", "Oxide.Rust.dll");
        }
        else
        {
            dll = Path.Combine(installPath, "RustDedicated_Data", "Managed", "Oxide.Rust.dll");
            if (!File.Exists(dll))
                dll = Path.Combine(installPath, "RustDedicated_Data", "Managed", "Oxide.Core.dll");
            if (!File.Exists(dll)) dll = Path.Combine(installPath, "oxide", "Oxide.Core.dll");
        }
        if (!File.Exists(dll)) return null;
        try
        {
            var info = FileVersionInfo.GetVersionInfo(dll);
            return info.ProductVersion ?? info.FileVersion;
        }
        catch { return null; }
    }

    public static bool IsCarbonInstalled(string installPath) =>
        File.Exists(Path.Combine(installPath, "carbon", "managed", "Carbon.Common.dll"))
        || File.Exists(Path.Combine(installPath, "carbon", "managed", "Carbon.dll"))
        || File.Exists(Path.Combine(installPath, "Carbon.Common", "Carbon.Common.dll"))
        || File.Exists(Path.Combine(installPath, "HarmonyMods", "Carbon.Loader.dll"));

    public static string GetDetectedFramework(string installPath)
    {
        var oxide = GetInstalledOxideVersion(installPath);
        var carbon = IsCarbonInstalled(installPath);
        return (oxide != null, carbon) switch
        {
            (true, true)  => "Conflict: Oxide and Carbon both detected",
            (true, false) => string.IsNullOrWhiteSpace(oxide) ? "Oxide / uMod" : $"Oxide / uMod {oxide}",
            (false, true) => GetCarbonVersion(installPath) is { Length: > 0 } version
                ? $"Carbon {version}"
                : "Carbon",
            _ => "Vanilla (no mod framework detected)",
        };
    }

    public static List<InstalledModPlugin> GetInstalledPlugins(string installPath)
    {
        var result = new List<InstalledModPlugin>();
        AddPlugins(result, "Oxide", Path.Combine(installPath, "oxide", "plugins"));
        AddPlugins(result, "Carbon", Path.Combine(installPath, "carbon", "plugins"));
        return result
            .OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(p => p.Framework, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static ModFrameworkPaths? GetActiveFrameworkPaths(string installPath)
    {
        var oxide = GetInstalledOxideVersion(installPath) != null;
        var carbon = IsCarbonInstalled(installPath);
        if (oxide == carbon) return null; // neither installed, or an unsupported dual-framework conflict

        return oxide
            ? new ModFrameworkPaths(
                "Oxide / uMod",
                Path.Combine(installPath, "oxide"),
                Path.Combine(installPath, "oxide", "plugins"),
                Path.Combine(installPath, "oxide", "config"),
                OxideExtensionDirectory(installPath))
            : new ModFrameworkPaths(
                "Carbon",
                Path.Combine(installPath, "carbon"),
                Path.Combine(installPath, "carbon", "plugins"),
                Path.Combine(installPath, "carbon", "configs"),
                Path.Combine(installPath, "carbon", "extensions"));
    }

    public static bool OpenExistingFolder(string path)
    {
        if (!Directory.Exists(path)) return false;
        try
        {
            // Headless Linux servers have no file manager; xdg-open then fails and the caller reports it.
            Process.Start(new ProcessStartInfo(OperatingSystem.IsWindows() ? "explorer.exe" : "xdg-open", path)
            {
                UseShellExecute = OperatingSystem.IsWindows(),
            });
            return true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    private static string? GetCarbonVersion(string installPath)
    {
        var candidates = new[]
        {
            Path.Combine(installPath, "HarmonyMods", "Carbon.Loader.dll"),
            Path.Combine(installPath, "carbon", "managed", "Carbon.Common.dll"),
            Path.Combine(installPath, "Carbon.Common", "Carbon.Common.dll"),
        };
        foreach (var candidate in candidates.Where(File.Exists))
        {
            try
            {
                var info = FileVersionInfo.GetVersionInfo(candidate);
                return info.ProductVersion ?? info.FileVersion;
            }
            catch { }
        }
        return null;
    }

    private sealed record RogueRustInstallChange(
        RogueRustInstallTarget Target,
        string DestinationPath,
        string TemporaryPath,
        string? BackupPath)
    {
        public bool Committed { get; set; }
    }

    private static void AddPlugins(List<InstalledModPlugin> target, string framework, string directory)
    {
        if (!Directory.Exists(directory)) return;
        try
        {
            foreach (var path in Directory.EnumerateFiles(directory, "*", SearchOption.TopDirectoryOnly))
            {
                var fileName = Path.GetFileName(path);
                var lower = fileName.ToLowerInvariant();
                var enabled = lower.EndsWith(".cs", StringComparison.Ordinal)
                    || lower.EndsWith(".dll", StringComparison.Ordinal);
                var disabled = lower.EndsWith(".disabled", StringComparison.Ordinal)
                    || lower.EndsWith(".cs.off", StringComparison.Ordinal)
                    || lower.EndsWith(".dll.off", StringComparison.Ordinal);
                if (!enabled && !disabled) continue;

                var name = fileName;
                foreach (var suffix in new[] { ".disabled", ".off", ".cs", ".dll" })
                    if (name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                        name = name[..^suffix.Length];

                target.Add(new InstalledModPlugin
                {
                    Name = name,
                    Framework = framework,
                    FileName = fileName,
                    FullPath = path,
                    IsEnabled = enabled && !disabled,
                    LastModified = File.GetLastWriteTime(path),
                    // Source plugins carry their version in the [Info] attribute; compiled .dll plugins do not.
                    Version = lower.Contains(".cs", StringComparison.Ordinal)
                        ? RogueRustPluginCatalogService.ReadInstalledVersion(path) is { Length: > 0 } found ? found : null
                        : null,
                });
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static async Task ExtractArchiveAsync(
        byte[] bytes,
        string installPath,
        string prefix,
        IProgress<(int pct, string msg)>? progress)
    {
        var archivePath = Path.Combine(Path.GetTempPath(), $"highpop_{prefix}_{Guid.NewGuid():N}.zip");
        try
        {
            await File.WriteAllBytesAsync(archivePath, bytes);
            Directory.CreateDirectory(installPath);
            Report(progress, 65, $"Extracting {prefix} into the Rust server...");
            ZipFile.ExtractToDirectory(archivePath, installPath, overwriteFiles: true);
        }
        finally
        {
            try { File.Delete(archivePath); } catch { }
        }
    }

    private static void EnsureRustInstalled(string installPath)
    {
        if (!File.Exists(Path.Combine(installPath, HostPlatform.RustExecutableName)))
            throw new InvalidOperationException("Install the Rust dedicated server before installing a mod framework.");
    }

    private static string OxideExtensionDirectory(string installPath) => IsFerriteInstall(installPath)
        ? Path.Combine(installPath, "oxide", "extensions")
        : Path.Combine(installPath, "RustDedicated_Data", "Managed");

    /// <summary>
    /// True when Steam installed this server from a Ferrite (.NET 11) branch: new-engine,
    /// new-engine-release or new-engine-staging, or when it has bin/Ferrite.Engine.dll (a copied folder
    /// without Steam's install record). Other Ferrite.*.dll names are no guide: Unity servers ship some.
    /// </summary>
    internal static bool IsFerriteInstall(string installPath)
    {
        if (File.Exists(Path.Combine(installPath, "bin", "Ferrite.Engine.dll"))) return true;
        return FerriteBranch(installPath) != null;
    }

    /// <summary>The new-engine branch Steam recorded for this install, or null.</summary>
    internal static string? FerriteBranch(string installPath)
    {
        var record = Path.Combine(installPath, "steamapps", "appmanifest_258550.acf");
        try
        {
            if (!File.Exists(record)) return null;
            var match = System.Text.RegularExpressions.Regex.Match(File.ReadAllText(record),
                "\"BetaKey\"\\s*\"(new-engine[^\"]*)\"", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            return match.Success ? match.Groups[1].Value.ToLowerInvariant() : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    private static void EnsureUnityBuild(string installPath, string component)
    {
        if (IsFerriteInstall(installPath))
            throw new InvalidOperationException(
                $"This server is on a Rust Ferrite (new-engine) branch. HighPop only has the Unity build of {component}, " +
                "which does not run on Ferrite, so nothing was installed. Copy the Ferrite build in by hand.");
    }

    private static void Report(IProgress<(int pct, string msg)>? progress, int pct, string message) =>
        progress?.Report((pct, message));
}
