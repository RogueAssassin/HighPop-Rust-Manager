using System.Diagnostics;

namespace HighPop.Services;

// Removing a mod framework, so a server can go back to vanilla or switch to the other one.
public partial class ModManagerService
{
    /// <summary>Where removed plugins, configs and data are moved, inside the server folder.</summary>
    public const string RemovedContentFolder = "highpop-removed";

    /// <summary>Plugins, settings and saved data: kept unless the operator asks to remove them too.</summary>
    private static readonly string[] CarbonContent =
        ["plugins", "configs", "data", "lang", "extensions", "config.json"];

    /// <summary>
    /// Removes Carbon's own files. Carbon adds files without replacing Rust's, so nothing needs
    /// downloading afterwards.
    /// </summary>
    public static void RemoveCarbon(string installPath, bool removeContent)
    {
        EnsureRustStopped(installPath);
        var carbon = Path.Combine(installPath, "carbon");
        if (removeContent) SetContentAside(installPath, "carbon");
        else if (Directory.Exists(carbon))
        {
            foreach (var entry in new DirectoryInfo(carbon).GetFileSystemInfos())
                if (!CarbonContent.Contains(entry.Name, StringComparer.OrdinalIgnoreCase))
                    DeleteEntry(entry.FullName);
        }

        foreach (var relative in new[]
                 {
                     "winhttp.dll", "doorstop_config.ini", "libdoorstop.so", "carbon.sh", "Carbon.Common",
                     Path.Combine("HarmonyMods", "Carbon.Loader.dll"), Path.Combine("preload", "Carbon.Ferrite.dll"),
                 })
            DeleteEntry(Path.Combine(installPath, relative));
    }

    /// <summary>
    /// Removes Oxide. Oxide replaces some of Rust's own files, so the folders it patched are moved
    /// aside and <paramref name="restoreRustFiles"/> (a SteamCMD validate) puts Rust's originals back.
    /// If that fails, what was moved is returned and the server stays as it was.
    /// </summary>
    public static async Task RemoveOxideAsync(string installPath, bool removeContent, Func<Task> restoreRustFiles)
    {
        EnsureRustStopped(installPath);
        var ferrite = DetectEngine(installPath) == RustEngine.Ferrite;
        var patched = ferrite
            ? Path.Combine("bin", "Assembly-CSharp.dll")
            : Path.Combine("RustDedicated_Data", "Managed");
        // Proof that SteamCMD really restored the game, not only that it exited.
        var expected = Path.Combine(installPath, ferrite ? patched : Path.Combine(patched, "Assembly-CSharp.dll"));
        var original = Path.Combine(installPath, patched);
        var aside = original + ".highpop-removing";

        DeleteEntry(aside);
        var moved = File.Exists(original) || Directory.Exists(original);
        if (moved) Move(original, aside);
        try
        {
            await restoreRustFiles();
            if (!File.Exists(expected))
                throw new InvalidOperationException("Rust's original files were not restored.");
        }
        catch
        {
            if (moved)
            {
                DeleteEntry(original);
                Move(aside, original);
            }
            throw;
        }
        DeleteEntry(aside);

        foreach (var folder in ferrite ? new[] { "preload", "bin" } : ["."])
        {
            var directory = Path.Combine(installPath, folder);
            if (!Directory.Exists(directory)) continue;
            foreach (var file in Directory.GetFiles(directory, "Oxide.*"))
                File.Delete(file);
        }
        DeleteEntry(Path.Combine(installPath, "oxide", ".oxide"));
        DeleteEntry(Path.Combine(installPath, "oxide", "Oxide.Core.dll"));
        if (removeContent) SetContentAside(installPath, "oxide");
    }

    /// <summary>Moving files under a running server would break it, and Linux would allow it.</summary>
    private static void EnsureRustStopped(string installPath)
    {
        var executable = Path.GetFullPath(Path.Combine(installPath, HostPlatform.RustExecutableName));
        foreach (var process in Process.GetProcessesByName("RustDedicated"))
        {
            using (process)
            {
                string? running;
                try { running = process.MainModule?.FileName; }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { continue; }
                if (string.Equals(running, executable, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Stop the Rust server before removing a mod framework.");
            }
        }
    }

    private static void SetContentAside(string installPath, string folder)
    {
        var source = Path.Combine(installPath, folder);
        if (!Directory.Exists(source)) return;
        var kept = Path.Combine(installPath, RemovedContentFolder);
        Directory.CreateDirectory(kept);
        Directory.Move(source, Path.Combine(kept, $"{folder}-{DateTime.Now:yyyyMMdd-HHmmss-fff}"));
    }

    private static void Move(string from, string to)
    {
        if (Directory.Exists(from)) Directory.Move(from, to);
        else File.Move(from, to);
    }

    private static void DeleteEntry(string path)
    {
        if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
        else if (File.Exists(path)) File.Delete(path);
    }
}
