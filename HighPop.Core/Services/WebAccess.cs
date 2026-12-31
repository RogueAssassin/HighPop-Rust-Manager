using System.Text.RegularExpressions;

namespace HighPop.Services;

/// <summary>
/// What each web account may do. Viewers watch, moderators also read the console and manage
/// players, administrators do everything. Anything that changes the server and is not listed
/// here needs an administrator.
/// </summary>
internal static class WebAccess
{
    private static readonly HashSet<string> ModeratorActions = new(StringComparer.OrdinalIgnoreCase)
    {
        "kick", "ban", "unban", "mute", "unmute", "message", "teaminfo",
    };

    private static readonly Regex Address = new(
        @"\b(?:(?:25[0-5]|2[0-4]\d|1?\d?\d)\.){3}(?:25[0-5]|2[0-4]\d|1?\d?\d)(?::\d{1,5})?\b",
        RegexOptions.Compiled);

    private static int Rank(UserRole role) => role switch
    {
        UserRole.Admin => 2,
        UserRole.Moderator => 1,
        _ => 0,
    };

    public static bool Allows(UserRole role, UserRole needed) => Rank(role) >= Rank(needed);

    /// <summary>The least role that may make this request. The path has no repeated slashes.</summary>
    public static UserRole Required(string method, string path)
    {
        var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var onServer = parts.Length >= 4 && parts[0] == "api" && parts[1] == "servers";
        if (method == "GET")
            return onServer && parts[3] is "log" or "lists" or "records" ? UserRole.Moderator : UserRole.Viewer;
        return method == "POST" && onServer && parts.Length == 4 && parts[3] is "player" or "records"
            ? UserRole.Moderator
            : UserRole.Admin;
    }

    public static bool AllowsPlayerAction(UserRole role, string action) =>
        role == UserRole.Admin || (role == UserRole.Moderator && ModeratorActions.Contains(action));

    /// <summary>Rust writes player IP addresses into its log; only administrators see them.</summary>
    public static string HideAddresses(string line) => Address.Replace(line, "[address hidden]");
}
