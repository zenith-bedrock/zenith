using Zenith.World;

namespace Zenith.Player;

/// <summary>
/// Right-click item-use handoff for throwable items (splash/lingering potions, snowballs, arrows) and block-targeted
/// item uses (filling a glass bottle from water). Validated and applied on the GameLoop by <c>ItemUseSystem</c>.
/// </summary>
readonly record struct ItemUseIntent(
    int HotbarSlot,
    StackId ExpectedStack,
    bool HasBlockTarget = false,
    int BlockX = 0,
    int BlockY = 0,
    int BlockZ = 0,
    byte Face = 0)
{
    public static ItemUseIntent Air(int hotbarSlot, StackId expectedStack) =>
        new(hotbarSlot, expectedStack);

    public static ItemUseIntent OnBlock(int hotbarSlot, StackId expectedStack, int x, int y, int z, byte face) =>
        new(hotbarSlot, expectedStack, HasBlockTarget: true, x, y, z, face);
}
