using Zenith.Binary;

namespace Zenith.Packets;

/// <summary>
/// PlayerList (0x3f), protocol 2168+ shape (ADR §92). No more packet-level <c>Type</c> byte +
/// parallel per-entry arrays (uuid list, then add-only fields list, then trailing trusted-skin
/// bool list) — each entry is now a self-contained tagged union (<c>RemoveEntry | AddEntry</c>),
/// carrying its own action twice: once as the union's variant index, once again as the payload's
/// own leading member (same "double write" Cereal convention as §82's entity metadata). Zenith
/// never mixes Add/Remove in one packet (every call site sends exactly one entry of one type —
/// see <c>EntityProtocol.SendPlayerListAdd</c>/<c>SendPlayerListRemove</c>), so the packet-level
/// <see cref="Type"/> field stays as the domain API; only the wire encoding changed.
/// The old trailing "trusted skins" bool array is gone too — the flag now lives inside the skin
/// structure itself (<c>trusted_skin_flag</c> + <c>profile_hash</c>, same fields §91 already
/// found and fixed locally for <see cref="PlayerSkinPacket"/> — <see cref="SerializedSkin"/>'s
/// shared Write stops short of them for the same reason documented there).
/// </summary>
class PlayerListPacket : DataPacket, IEncodable, IDecodable
{
    public const byte TypeAdd = 0;
    public const byte TypeRemove = 1;

    private static readonly HashSet<string> TrustedSkinFlags = new(["Unset", "False", "True"], StringComparer.OrdinalIgnoreCase);

    public override int Id => (int)ProtocolInfo.PLAYER_LIST_PACKET;

    public byte Type { get; set; }
    public PlayerListEntry[] Entries { get; set; } = [];

    public Span<byte> Encode()
    {
        var writer = new BinaryStream();
        writer.WriteUnsignedVarInt(Id);
        writer.WriteUnsignedVarInt(Entries.Length);

        // Wire union index is RemoveEntry=0/AddEntry=1 (declaration order) — the OPPOSITE of
        // Zenith's own TypeAdd=0/TypeRemove=1 domain constants. Confirmed by reading gophertunnel's
        // playerListAction: it computes the variant separately (1 only when domain action==Add,
        // 0 otherwise) and leaves the *second* field ("legacy" action byte) as the unmodified
        // domain value — so the two "double write" fields are genuinely different values here,
        // not a repeat of the same one like §82's entity metadata. Caught live: sending Type
        // (0=Add) for both fields made a real client decode an intended Add as "remove".
        var wireVariant = Type == TypeAdd ? 1 : 0;

        foreach (var entry in Entries)
        {
            writer.WriteUnsignedVarInt(wireVariant);
            writer.WriteByte(Type); // payload's own action member — domain value, unmodified
            writer.WriteUuid(entry.Uuid);
            if (Type != TypeAdd) continue;

            writer.WriteVarLong(entry.ActorUniqueId);
            writer.WriteVarString(entry.Username);
            writer.WriteVarString(entry.XboxUserId);
            writer.WriteVarString(entry.PlayFabId);
            writer.WriteVarString(entry.PlatformChatId);
            writer.WriteInt(entry.BuildPlatform, BinaryStream.Endianess.Little);
            WriteSkin(ref writer, entry);
            writer.WriteBool(entry.IsTeacher);
            writer.WriteBool(entry.IsHost);
            writer.WriteBool(entry.IsSubClient);
            // NOTE: gophertunnel packs this as A|R<<8|G<<16|B<<24 then writes it big-endian —
            // net byte order [B,G,R,A]. Unverified against this little-endian write because the
            // only value Zenith ever sends is 0xffffffff (white), which is byte-identical either
            // way; revisit if a non-white player colour is ever needed (ADR §92).
            writer.WriteUInt(entry.Color, BinaryStream.Endianess.Little);
        }

        return writer.GetBufferDisposing();
    }

    private static void WriteSkin(ref BinaryStream writer, PlayerListEntry entry)
    {
        if (entry.Skin is { } full && full.Image.Data is { Length: > 0 })
            full.Write(ref writer);
        else if (entry.SkinRgba is { Length: > 0 } pixels && entry.SkinWidth > 0 && entry.SkinHeight > 0)
            SkinWire.Write(ref writer, entry.SkinId, pixels, entry.SkinWidth, entry.SkinHeight);
        else
            SkinWire.WritePlaceholder(ref writer, entry.SkinId);

        // trusted_skin_flag (name-coded enum) + profile_hash — same two fields §91 added locally
        // to PlayerSkinPacket; the old trailing per-packet "trusted skins" bool array is gone.
        writer.WriteVarString(entry.TrustedSkinFlag ?? (entry.Verified ? "true" : "false")); // lowercase as BDS (capture 005)
        writer.WriteVarString(entry.ProfileHash ?? "");
    }

    /// <summary>Reads what <see cref="Encode"/> writes (ADR §195): the BDS capture decodes and re-encodes to its own bytes.</summary>
    public void Decode(ref BinaryStream stream)
    {
        var count = stream.ReadUnsignedVarInt();
        var entries = new PlayerListEntry[count];
        for (var i = 0; i < count; i++)
        {
            var wireVariant = stream.ReadUnsignedVarInt();
            Type = stream.ReadByte();
            if (wireVariant != (Type == TypeAdd ? 1 : 0))
                throw new InvalidDataException($"PlayerList entry {i}: variant {wireVariant} does not match action {Type}.");
            var uuid = stream.ReadUuid();
            if (Type != TypeAdd)
            {
                entries[i] = PlayerListEntry.ForRemove(uuid);
                continue;
            }

            var uniqueId = stream.ReadVarLong();
            var username = stream.ReadVarString();
            var xuid = stream.ReadVarString();
            var playFabId = stream.ReadVarString();
            var platformChatId = stream.ReadVarString();
            var buildPlatform = stream.ReadInt(BinaryStream.Endianess.Little);
            var skin = SerializedSkin.Read(ref stream);
            // The enum is named Unset/False/True (Mojang's TrustedSkinFlag); BDS writes it in lower case. The spelling read is kept, so
            // a decoded entry re-encodes as it came.
            var trustedSkinFlag = stream.ReadVarString();
            if (!TrustedSkinFlags.Contains(trustedSkinFlag))
                throw new InvalidDataException($"PlayerList entry {i}: trusted skin flag '{trustedSkinFlag}'.");
            var profileHash = stream.ReadVarString();
            entries[i] = new PlayerListEntry
            {
                Uuid = uuid,
                ActorUniqueId = uniqueId,
                Username = username,
                XboxUserId = xuid,
                PlayFabId = playFabId,
                PlatformChatId = platformChatId,
                BuildPlatform = buildPlatform,
                SkinId = skin.Id,
                Skin = skin,
                Verified = string.Equals(trustedSkinFlag, "True", StringComparison.OrdinalIgnoreCase),
                TrustedSkinFlag = trustedSkinFlag,
                ProfileHash = profileHash,
                IsTeacher = stream.ReadBool(),
                IsHost = stream.ReadBool(),
                IsSubClient = stream.ReadBool(),
                Color = stream.ReadUInt(BinaryStream.Endianess.Little),
            };
        }

        Entries = entries;
    }
}

readonly struct PlayerListEntry
{
    public Guid Uuid { get; init; }
    public long ActorUniqueId { get; init; }
    public string Username { get; init; }
    public string XboxUserId { get; init; }
    /// <summary>Server-verified PlayFab id; Zenith has no PlayFab integration, so it is always empty.</summary>
    public string PlayFabId { get; init; }
    public string PlatformChatId { get; init; }
    public int BuildPlatform { get; init; }
    public string SkinId { get; init; }
    public SerializedSkin? Skin { get; init; }
    public byte[]? SkinRgba { get; init; }
    public uint SkinWidth { get; init; }
    public uint SkinHeight { get; init; }
    public bool IsTeacher { get; init; }
    public bool IsHost { get; init; }
    public bool IsSubClient { get; init; }
    public uint Color { get; init; }
    public bool Verified { get; init; }
    /// <summary>The trusted-skin flag as a decoded packet spelled it; Zenith's own sends derive it from <see cref="Verified"/>.</summary>
    public string? TrustedSkinFlag { get; init; }
    /// <summary>The skin's profile hash; Zenith sends none.</summary>
    public string? ProfileHash { get; init; }

    public static PlayerListEntry ForAdd(
        Guid uuid,
        long uniqueId,
        string username,
        SerializedSkin? skin = null,
        byte[]? skinRgba = null,
        uint skinWidth = 0,
        uint skinHeight = 0,
        bool verified = false,
        string xboxUserId = "",
        string platformChatId = "",
        int buildPlatform = -1) => new()
    {
        Uuid = uuid,
        ActorUniqueId = uniqueId,
        Username = username,
        XboxUserId = xboxUserId ?? "",
        PlayFabId = "",
        PlatformChatId = platformChatId ?? "",
        BuildPlatform = buildPlatform,
        SkinId = skin?.Id is { Length: > 0 } id ? id : $"{username}.Zenith",
        Skin = skin,
        SkinRgba = skinRgba,
        SkinWidth = skinWidth,
        SkinHeight = skinHeight,
        Color = 0xffffffff,
        Verified = verified
    };

    public static PlayerListEntry ForRemove(Guid uuid) => new()
    {
        Uuid = uuid,
        Username = "",
        XboxUserId = "",
        PlayFabId = "",
        PlatformChatId = "",
        SkinId = ""
    };
}
