namespace HighPop.Services;

/// <summary>
/// One row of the Mods page "All plugins" list: a plugin from the RogueRust catalog (installed or
/// not) or an installed plugin that the catalog does not know about, with its versions side by side.
/// </summary>
public sealed class PluginListEntry
{
    public string Name { get; init; } = string.Empty;
    public string FileName { get; init; } = string.Empty;
    /// <summary>Oxide or Carbon when the file is installed; empty otherwise.</summary>
    public string Framework { get; init; } = string.Empty;
    public string? InstalledVersion { get; init; }
    /// <summary>Newest published version; empty for plugins the catalog does not list.</summary>
    public string LatestVersion { get; init; } = string.Empty;
    public bool IsInstalled { get; init; }
    public bool IsEnabled { get; init; } = true;
    public bool UpdateAvailable { get; init; }
    /// <summary>The catalog entry used to install or update this row; null for third-party plugins.</summary>
    public RogueRustCatalogPlugin? Catalog { get; init; }

    public string DetailText => Framework.Length == 0 ? FileName : $"{FileName} · {Framework}";
    public string InstalledText => !IsInstalled ? "Not installed"
        : string.IsNullOrEmpty(InstalledVersion) ? "Unknown" : $"v{InstalledVersion}";
    public string LatestText => LatestVersion.Length == 0 ? "Not in catalog" : $"v{LatestVersion}";
    public string StatusText => !IsInstalled ? "Available"
        : !IsEnabled ? "Disabled"
        : UpdateAvailable ? "Update available"
        : Catalog == null ? "Installed" : "Up to date";
    public bool HasAction => Catalog != null && (!IsInstalled || UpdateAvailable);
    public string ActionText => !IsInstalled ? "Install" : "Update";

    /// <summary>
    /// Merges the catalog (already annotated with installed versions) with the plugin files found on
    /// disk. Sorted A to Z by name. Installed files that the catalog does not list keep a row of
    /// their own so nothing on disk is hidden.
    /// </summary>
    public static List<PluginListEntry> Build(
        IEnumerable<RogueRustCatalogPlugin> catalog,
        IEnumerable<InstalledModPlugin> installed)
    {
        var files = installed.ToList();
        var matched = new HashSet<InstalledModPlugin>();
        var entries = new List<PluginListEntry>();

        foreach (var plugin in catalog)
        {
            // InstalledModPlugin.Name is the file name without .cs/.dll/.off/.disabled.
            var file = files.FirstOrDefault(f =>
                f.Name.Equals(Path.GetFileNameWithoutExtension(plugin.FileName), StringComparison.OrdinalIgnoreCase));
            if (file != null) matched.Add(file);
            entries.Add(new PluginListEntry
            {
                Name = plugin.Name,
                FileName = plugin.FileName,
                Framework = file?.Framework ?? string.Empty,
                InstalledVersion = plugin.InstalledVersion,
                LatestVersion = plugin.Version,
                IsInstalled = plugin.IsInstalled,
                IsEnabled = file?.IsEnabled ?? true,
                UpdateAvailable = plugin.UpdateAvailable,
                Catalog = plugin,
            });
        }

        foreach (var file in files.Where(f => !matched.Contains(f)))
        {
            entries.Add(new PluginListEntry
            {
                Name = file.Name,
                FileName = file.FileName,
                Framework = file.Framework,
                InstalledVersion = file.Version,
                IsInstalled = true,
                IsEnabled = file.IsEnabled,
            });
        }

        entries.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        return entries;
    }
}
