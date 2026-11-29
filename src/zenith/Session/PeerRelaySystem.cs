using Zenith.Gameplay.Runtime;
using Zenith.Packets;

namespace Zenith.Session;

/// <summary>A cosmetic change a client asked to show to its peers, decoded on the network thread and relayed by the loop.</summary>
abstract record PeerRelayRequest;

/// <summary>Mid-game skin change (PlayerSkin), already checked against the sender's uuid.</summary>
sealed record SkinRelayRequest(
    SerializedSkin Skin, string SkinName, string OldSkinName, bool IsVerified, byte[]? ClassicRgba, uint Width, uint Height)
    : PeerRelayRequest;

/// <summary>An emote the sender played, already checked against the sender's runtime id.</summary>
sealed record EmoteRelayRequest(string EmoteId, uint TickLength, string Xuid, string PlatformChatId) : PeerRelayRequest;

/// <summary>
/// Relays skins and emotes to peers on the game loop (ADR §183): peer fan-out is ordered with the arrival and departure
/// announcements, which the loop also makes, so a peer never hears about a player it was not (or no longer) shown. The subject's
/// session skin is written here too, because the arrival announcement reads it on the loop. Lives with the session layer because
/// the skin is a wire value (ADR §49).
/// </summary>
[GameSystem("peer-relay")]
sealed class PeerRelaySystem : IGameSystem
{
    /// <summary>Same throttle the handler applied before (§53): one emote per second.</summary>
    public const ulong EmoteCooldownTicks = 20;

    public void Tick(GameClock clock, IReadOnlyList<Player.Player> online)
    {
        foreach (var player in online)
        {
            var session = player.Session;
            while (session.TryTakePeerRelay(out var request))
            {
                if (!player.IsInGame) continue;
                switch (request)
                {
                    case SkinRelayRequest skin:
                        if (skin.ClassicRgba is { } rgba)
                        {
                            player.SkinRgba = rgba;
                            player.SkinWidth = skin.Width;
                            player.SkinHeight = skin.Height;
                        }
                        PeerRelay.RelaySkin(player, skin.Skin, skin.SkinName, skin.OldSkinName, skin.IsVerified, online);
                        break;

                    case EmoteRelayRequest emote:
                        if (player.IsDead) break;
                        var tick = clock.CurrentTick;
                        if (player.Replicated.LastEmoteTick != 0 && tick - player.Replicated.LastEmoteTick < EmoteCooldownTicks) break;
                        player.Replicated.LastEmoteTick = tick;
                        var xuid = !string.IsNullOrEmpty(session.Profile.Xuid) ? session.Profile.Xuid : emote.Xuid;
                        var platformChatId = !string.IsNullOrEmpty(session.Profile.PlatformChatId)
                            ? session.Profile.PlatformChatId
                            : emote.PlatformChatId;
                        PeerRelay.RelayEmote(player, emote.EmoteId, emote.TickLength, xuid, platformChatId, online);
                        break;
                }
            }
        }
    }
}
