namespace Zenith.Player;

/// <summary>
/// What a name the client chose for itself may contain (ADR §204). An Xbox gamertag is vouched for by the issuer; a self-signed or
/// offline name is whatever the client sent, and it ends up in chat, the player list and the log. It must be 1–32 characters, with no
/// control characters (newlines included), no formatting code (§) and no leading or trailing space.
/// </summary>
static class PlayerNames
{
    public const int MaxLength = 32;

    public static bool IsValidSelfAsserted(string? name) =>
        !string.IsNullOrEmpty(name) && name.Length <= MaxLength && name.Trim().Length == name.Length &&
        !name.Any(c => char.IsControl(c) || c == '\u00a7' || char.IsSurrogate(c) || c is '\u2028' or '\u2029');
}
