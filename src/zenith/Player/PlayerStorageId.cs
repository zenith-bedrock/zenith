using System.Security.Cryptography;
using System.Text;
using Zenith.Gameplay.Permissions;

namespace Zenith.Player;

/// <summary>
/// Where a player's data is stored (ADR §204). A verified identity keeps its UUID. An asserted one (self-signed or offline) is
/// mapped into its own namespace: the first 16 bytes of SHA-256("zenith:self-asserted:" + uuid), shaped as a version 8 UUID, so it
/// can never equal a verified player's key. The mapping is fixed: it is part of the world format.
/// </summary>
static class PlayerStorageId
{
    private const string SelfAssertedPrefix = "zenith:self-asserted:";

    public static Guid For(Guid uuid, IdentityTrust trust) => trust == IdentityTrust.Authenticated ? uuid : SelfAsserted(uuid);

    public static Guid SelfAsserted(Guid uuid)
    {
        Span<byte> hash = stackalloc byte[32];
        SHA256.HashData(Encoding.UTF8.GetBytes(SelfAssertedPrefix + uuid.ToString("D")), hash);
        var bytes = hash[..16];
        bytes[6] = (byte)((bytes[6] & 0x0F) | 0x80); // version 8: custom
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80); // RFC 4122 variant
        return new Guid(bytes, bigEndian: true);
    }
}
