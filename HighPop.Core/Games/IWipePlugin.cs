using HighPop.Models;

namespace HighPop.Games;

/// <summary>
/// Implemented by plugins that support world wipes. A wipe empties one save folder
/// except for the entries the plugin says survive it.
/// </summary>
public interface IWipePlugin
{
    /// <summary>The save folder, relative to InstallPath.</summary>
    string GetWipeFolder(GameServer server);

    /// <summary>
    /// Whether a file or folder directly inside the save folder is kept. A full wipe
    /// removes player progress as well; a map wipe keeps it.
    /// </summary>
    bool SurvivesWipe(GameServer server, string name, bool fullWipe);
}
