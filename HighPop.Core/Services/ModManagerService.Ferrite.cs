using System.Formats.Tar;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace HighPop.Services;

/// <summary>Rust ships two server engines: Unity (the long-standing one) and Ferrite (.NET 11).</summary>
public enum RustEngine { Unity, Ferrite }

/// <summary>
/// Ferrite installs. Both frameworks load from the server's preload/ folder, so the server still
/// starts with RustDedicated. Carbon publishes Ferrite builds as GitHub releases with SHA-256
/// digests; Oxide publishes them on its download host with an MD5 file only.
/// </summary>
public sealed partial class ModManagerService
{
    internal const string OxideFerriteHost = "downloads.oxidemod.com";

    /// <summary>
    /// Read from the game files, not the settings, so a branch change that has not been
    /// downloaded yet does not count. Unity player data wins over leftover Ferrite files.
    /// </summary>
    public static RustEngine DetectEngine(string installPath)
    {
        var unity = File.Exists(Path.Combine(installPath, "UnityPlayer.dll"))
                    || File.Exists(Path.Combine(installPath, "UnityPlayer.so"))
                    || File.Exists(Path.Combine(installPath, "RustDedicated_Data", "globalgamemanagers"));
        return !unity && File.Exists(Path.Combine(installPath, "bin", "Assembly-CSharp.dll"))
            ? RustEngine.Ferrite
            : RustEngine.Unity;
    }

    /// <summary>The Steam beta branch recorded for the installed files; empty means the public branch.</summary>
    internal static string ReadInstalledBranch(string installPath)
    {
        try
        {
            var manifest = Path.Combine(installPath, "steamapps", "appmanifest_258550.acf");
            if (!File.Exists(manifest)) return string.Empty;
            var match = Regex.Match(File.ReadAllText(manifest), "\"BetaKey\"\\s*\"([^\"]*)\"", RegexOptions.IgnoreCase);
            return match.Success ? match.Groups[1].Value : string.Empty;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return string.Empty; }
    }

    /// <summary>Carbon has no release for the public Ferrite branch yet, so it uses the release build.</summary>
    internal static string CarbonFerriteTag(string branch) =>
        branch.Contains("staging", StringComparison.OrdinalIgnoreCase)
            ? "staging_ferrite_build"
            : "release_ferrite_build";

    internal static string CarbonFerriteAsset =>
        OperatingSystem.IsWindows() ? "Carbon.Windows.Release.Ferrite.zip" : "Carbon.Linux.Release.Ferrite.tar.gz";

    internal static string OxideFerriteUrl(string branch)
    {
        var folder = branch.Trim().ToLowerInvariant() switch
        {
            "new-engine-staging" => "ferrite-staging",
            "new-engine-release" => "ferrite-release",
            _ => "ferrite",
        };
        return $"https://{OxideFerriteHost}/artifacts/Oxide.Rust/{folder}/{OxideAsset}";
    }

    /// <summary>Throws unless the bytes match the published MD5. MD5 detects damage; HTTPS and the host lock carry the trust.</summary>
    internal static void VerifyOxideFerrite(byte[] bytes, string publishedMd5)
    {
        var expected = publishedMd5.Trim();
        if (expected.Length != 32 || !expected.All(char.IsAsciiHexDigit))
            throw new InvalidDataException("Oxide did not publish a usable checksum for this build; nothing was installed.");
        if (!Convert.ToHexString(MD5.HashData(bytes)).Equals(expected, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The Oxide Ferrite download failed its checksum; nothing was installed.");
    }

    internal static void ValidateOxideFerriteArchive(byte[] bytes) => RequireZipEntries(bytes, "Oxide Ferrite",
        "bin/Assembly-CSharp.dll", "oxide/.oxide/Oxide.Rust.dll", "oxide/.oxide/Oxide.Core.dll",
        "preload/Oxide.Rust.Bootstrap.dll");

    internal static void ValidateCarbonFerriteArchive(byte[] bytes)
    {
        string[] required = ["carbon/managed/Carbon.dll", "preload/Carbon.Ferrite.dll"];
        if (OperatingSystem.IsWindows()) { RequireZipEntries(bytes, "Carbon Ferrite", required); return; }

        using var tar = new TarReader(new GZipStream(new MemoryStream(bytes), CompressionMode.Decompress));
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (tar.GetNextEntry() is { } entry)
            names.Add(entry.Name.StartsWith("./", StringComparison.Ordinal) ? entry.Name[2..] : entry.Name);
        if (!required.All(names.Contains))
            throw new InvalidDataException("The downloaded Carbon Ferrite archive is missing required files.");
    }

    private static void RequireZipEntries(byte[] bytes, string what, params string[] required)
    {
        using var archive = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
        var paths = archive.Entries.Select(e => e.FullName.Replace('\\', '/'))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!required.All(paths.Contains))
            throw new InvalidDataException($"The downloaded {what} archive is missing required files.");
    }

    private async Task InstallOxideFerriteAsync(string installPath, IProgress<(int pct, string msg)>? progress)
    {
        var url = OxideFerriteUrl(ReadInstalledBranch(installPath));
        Report(progress, 0, "Resolving the latest Oxide Ferrite pre-release build...");
        var md5 = System.Text.Encoding.UTF8.GetString(await DownloadFromOxideAsync(url + ".md5"));
        Report(progress, 15, "Downloading Oxide for Ferrite...");
        var bytes = await DownloadFromOxideAsync(url);
        VerifyOxideFerrite(bytes, md5);
        ValidateOxideFerriteArchive(bytes);
        await ExtractArchiveAsync(bytes, installPath, "oxide", progress);
        Report(progress, 100,
            $"Oxide for Ferrite {GetInstalledOxideVersion(installPath)} installed (pre-release). Restart Rust to load it.{FerritePluginWarning(installPath)}");
    }

    private static async Task<byte[]> DownloadFromOxideAsync(string url)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.UserAgent.ParseAdd($"HighPop-Rust-Manager/{AppInfo.Version}");
        using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
        response.EnsureSuccessStatusCode();
        var final = response.RequestMessage?.RequestUri;
        if (final is null || final.Scheme != Uri.UriSchemeHttps
            || !final.Host.Equals(OxideFerriteHost, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The Oxide download was redirected to another host; nothing was installed.");
        if (response.Content.Headers.ContentLength > MaxFrameworkArchiveBytes)
            throw new InvalidDataException("The Oxide download is unexpectedly large; nothing was installed.");
        return await response.Content.ReadAsByteArrayAsync();
    }

    private async Task InstallCarbonFerriteAsync(string installPath, IProgress<(int pct, string msg)>? progress)
    {
        var tag = CarbonFerriteTag(ReadInstalledBranch(installPath));
        Report(progress, 0, "Resolving the latest Carbon Ferrite release...");
        var (asset, bytes) = await DownloadVerifiedReleaseAssetAsync(
            CarbonReleaseRepo, CarbonFerriteAsset, progress, 15, tag);
        Report(progress, 55, $"SHA-256 verified for {asset.Name} ({asset.Release}).");
        ValidateCarbonFerriteArchive(bytes);
        if (OperatingSystem.IsWindows())
            await ExtractArchiveAsync(bytes, installPath, "carbon", progress);
        else
            await TarFile.ExtractToDirectoryAsync(
                new GZipStream(new MemoryStream(bytes), CompressionMode.Decompress), installPath, overwriteFiles: true);
        Report(progress, 100,
            $"Carbon installed and verified ({asset.Release}). Restart Rust to load it.{FerritePluginWarning(installPath)}");
    }

    /// <summary>Latest published Ferrite build for each framework, for the branch installed here.</summary>
    public async Task<string> DescribeLatestFerriteBuildsAsync(string installPath)
    {
        var branch = ReadInstalledBranch(installPath);
        string carbon, oxide;
        try
        {
            var release = ParseLatestReleaseAsset(
                await GetStringAsync($"https://api.github.com/repos/{CarbonReleaseRepo}/releases/tags/{CarbonFerriteTag(branch)}"),
                CarbonReleaseRepo, CarbonFerriteAsset);
            carbon = release.Release;
        }
        catch (Exception ex) { carbon = $"Carbon unavailable ({ex.Message})"; }
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Head, OxideFerriteUrl(branch));
            using var response = await Http.SendAsync(request);
            response.EnsureSuccessStatusCode();
            oxide = response.Content.Headers.LastModified is { } at
                ? $"Oxide pre-release published {at.UtcDateTime:yyyy-MM-dd}"
                : "Oxide pre-release available";
        }
        catch (Exception ex) { oxide = $"Oxide unavailable ({ex.Message})"; }
        return $"{carbon} · {oxide}";
    }

    /// <summary>A sentence to show when Ferrite meets plugins that may have been written for Unity; otherwise empty.</summary>
    public static string FerritePluginWarning(string installPath) =>
        DetectEngine(installPath) == RustEngine.Ferrite && GetInstalledPlugins(installPath).Any(p => p.IsEnabled)
            ? " Warning: this server has plugins that may have been written for Unity. Ferrite can fail to load them, so test each one."
            : string.Empty;

    /// <summary>The published RogueRust DLL is the Unity (net48) build; no Ferrite build has been released.</summary>
    public const string RogueRustFerriteBlockedMessage =
        "RogueRust has no published Ferrite build yet, so HighPop does not install it on a Ferrite server. " +
        "If HighPop 1.5.14 installed it here, delete Oxide.Ext.RogueRust.dll from carbon/extensions.";

    public static string RogueRustNoTargetMessage(string installPath) =>
        DetectEngine(installPath) == RustEngine.Ferrite
            ? RogueRustFerriteBlockedMessage
            : "RogueRust requires Oxide/uMod or Carbon. Install a mod framework first.";
}
