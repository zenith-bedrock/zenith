using Zenith.Nbt;
using Zenith.World;

namespace Zenith.Gameplay.Inventory;

/// <summary>
/// A loaded crossbow's arrow (ADR §403), as BDS saves it in the crossbow's user data and Falcon's <c>putChargedArrow</c> writes it: a
/// <c>chargedItem</c> compound holding the whole arrow stack (<c>Name</c>, <c>Count</c> 1, <c>Damage</c> = the arrow's aux,
/// <c>WasPickedUp</c>) and the tick it was loaded (<c>LoadTick</c>). The client reads the stack: without its <c>Count</c> it shows the
/// crossbow unloaded. The tag travels and persists with the stack's other user data (ADR §148, §189).
/// </summary>
static class CrossbowCharge
{
    private const string ChargedKey = "chargedItem";

    /// <summary>The loaded arrow: its item name, its aux (a tipped arrow's potion + 1) and the tick it was loaded.</summary>
    public readonly record struct Charge(string Name, int Aux, long LoadTick);

    public static bool TryRead(StackId crossbow, out Charge charge)
    {
        charge = default;
        if (Root(crossbow) is not { } root || !root.TryGetCompound(ChargedKey, out var item)) return false;
        if (!item.TryGetString("Name", out var name) || name.Length == 0) return false;
        var aux = item.TryGet("Damage", out var damage) && damage.TryGetShort(out var shortAux) ? shortAux : 0;
        item.TryGetInt("LoadTick", out var loadTick);
        charge = new Charge(name, aux, loadTick);
        return true;
    }

    public static bool IsLoaded(StackId crossbow) => TryRead(crossbow, out _);

    /// <summary><paramref name="crossbow"/> loaded with one <paramref name="arrowName"/> of <paramref name="aux"/> at <paramref name="tick"/>.</summary>
    public static StackId Load(StackId crossbow, string arrowName, int aux, ulong tick)
    {
        var root = Root(crossbow) ?? new NbtCompound();
        var item = new NbtCompound()
            .SetString("Name", arrowName)
            .SetByte("Count", 1)
            .SetShort("Damage", (short)aux)
            .SetBool("WasPickedUp", false)
            .SetInt("LoadTick", unchecked((int)tick));
        root.SetCompound(ChargedKey, item);
        return WithRoot(crossbow, root);
    }

    /// <summary><paramref name="crossbow"/> with its arrow shot: every other tag is kept.</summary>
    public static StackId Unload(StackId crossbow)
    {
        if (Root(crossbow) is not { } root || !root.Remove(ChargedKey)) return crossbow;
        return WithRoot(crossbow, root);
    }

    private static NbtCompound? Root(StackId stack)
    {
        if (stack.Data.TagBase64 is not { } tag) return null;
        var decoded = NbtCodec.Decode(Convert.FromBase64String(tag), NbtEncoding.LittleEndian);
        return decoded.Root.Tag.TryGetCompound(out var root) ? root : null;
    }

    private static StackId WithRoot(StackId stack, NbtCompound root)
    {
        var tag = root.Count == 0 ? null
            : Convert.ToBase64String(NbtCodec.Encode(new NbtNamedTag("", NbtTag.Compound(root)), NbtEncoding.LittleEndian));
        return new StackId(stack.Kind, stack.Value, stack.Aux, new ItemUserData(stack.Damage, tag));
    }
}
