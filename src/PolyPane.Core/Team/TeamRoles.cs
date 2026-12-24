namespace PolyPane.Core.Team;

/// <summary>Who is calling the team service; the desktop sends it in <see cref="TeamRoles.HeaderName"/>.</summary>
public enum TeamRole
{
    Viewer,
    Reviewer,
    Admin
}

public static class TeamRoles
{
    /// <summary>The header the desktop sends; the server reads it to pick the caller's role.</summary>
    public const string HeaderName = "X-PolyPane-Role";

    /// <summary>
    /// Missing or unknown values fall back to <see cref="TeamRole.Admin"/> so a client that
    /// predates roles keeps working against a token-protected server.
    /// </summary>
    public static TeamRole Parse(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "viewer" => TeamRole.Viewer,
        "reviewer" => TeamRole.Reviewer,
        _ => TeamRole.Admin
    };

    public static string ToHeaderValue(TeamRole role) => role.ToString().ToLowerInvariant();
}

/// <summary>
/// Role rules shared by the desktop and the server. Reading the team view is open to every
/// role; everything that changes it needs at least <see cref="TeamRole.Reviewer"/>.
/// </summary>
public static class TeamPermissions
{
    public static bool CanPushSnapshot(TeamRole role) => role is TeamRole.Reviewer or TeamRole.Admin;

    public static bool CanSubmitApproval(TeamRole role) => role is TeamRole.Reviewer or TeamRole.Admin;

    public static bool CanDecideApproval(TeamRole role) => role is TeamRole.Reviewer or TeamRole.Admin;
}
