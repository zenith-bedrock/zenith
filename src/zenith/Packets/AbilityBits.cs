namespace Zenith.Packets;

/// <summary>Bits / camadas do abilities payload Bedrock (wire).</summary>
static class AbilityBits
{
    public const int Build = 0;
    public const int Mine = 1;
    public const int DoorsAndSwitches = 2;
    public const int OpenContainers = 3;
    public const int AttackPlayers = 4;
    public const int AttackMobs = 5;
    public const int Invulnerable = 8;
    public const int Flying = 9;
    public const int MayFly = 10;
    public const int InstantBuild = 11;
    public const int FlySpeed = 13;
    public const int WalkSpeed = 14;
    public const int VerticalFlySpeed = 19;

    /// <summary>BDS marks all 20 abilities as set (mask 0xFFFFF; captures 029 and 032, ADR §209).</summary>
    public const int Count = 20;
    public const ushort LayerBase = 1;
    /// <summary>Number of ability layers written — distinct from <see cref="LayerBase"/> (layer type id).</summary>
    public const byte LayerCount = 1;

    public const byte PlayerPermissionMember = 1;
    public const byte PlayerPermissionOperator = 2;
    public const byte CommandPermissionNormal = 0;

    public const int WireGameModeSurvival = 0;
    public const int WireGameModeCreative = 1;

    public static uint Bit(int index) => 1u << index;
}
