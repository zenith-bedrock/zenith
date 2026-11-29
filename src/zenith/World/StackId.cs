namespace Zenith.World;

/// <summary>
/// Discriminated stack identity (ADR §55). Never compare <see cref="Value"/> across kinds.
/// </summary>
enum StackKind : byte
{
    Block = 1,
    Item = 2
}

/// <summary>
/// Inventory / chest / craft / floor-drop identity.
/// Block Value = <c>BlockRuntimeId</c>; Item Value = <c>ItemNetworkId</c>.
/// <see cref="Aux"/> is the item's variant value (bed or banner colour, tipped-arrow potion, ...; ADR §147):
/// part of the identity, so stacks that differ only in aux never merge or match. <see cref="Data"/> is its user data
/// (today the wear of a durable item; ADR §148), part of the identity for the same reason: it is what makes a stack
/// "the same stack" (BDS's stackability), and carrying it here means every path that moves a stack carries it too.
/// Blocks carry their state in the runtime id and always have aux 0 and no user data.
/// </summary>
readonly record struct StackId
{
    /// <summary>Largest aux the wire carries (unsigned 16-bit; 32767 is the recipe wildcard and is never a stack's aux).</summary>
    public const int MaxAux = short.MaxValue - 1;

    public StackKind Kind { get; }

    public int Value { get; }

    public int Aux { get; }

    public ItemUserData Data { get; }

    /// <summary>Wear of a durable item (0 = new); shorthand for <c>Data.Damage</c>.</summary>
    public int Damage => Data.Damage;

    public StackId(StackKind kind, int value, int aux = 0, ItemUserData data = default)
    {
        if (kind == StackKind.Block && (value == Blocks.Air || value != Blocks.NormalizeMergeRuntimeId(value)))
            throw new ArgumentOutOfRangeException(nameof(value), value,
                "a block stack is the block's item form (StackId.FromBlock normalises it) and is never air (that is StackId.Empty)");
        if (aux < 0 || aux > MaxAux)
            throw new ArgumentOutOfRangeException(nameof(aux), aux, $"aux must be 0..{MaxAux}");
        if (kind == StackKind.Block && aux != 0)
            throw new ArgumentOutOfRangeException(nameof(aux), aux, "a block stack carries its state in the runtime id, not aux");
        if (kind == StackKind.Block && !data.IsDefault)
            throw new ArgumentOutOfRangeException(nameof(data), data, "a block stack has no user data");
        Kind = kind;
        Value = value;
        Aux = aux;
        Data = data;
    }

    /// <summary>The same stack kind with <paramref name="damage"/> points of wear.</summary>
    public StackId WithDamage(int damage) => new(Kind, Value, Aux, new ItemUserData(damage, Data.TagBase64));

    /// <summary>
    /// The stack of a block: its item form (a chest facing is the chest, a block state is its family's default state; ADR §188), or
    /// <see cref="Empty"/> for air. Every block stack is made here, so two stacks of one item are always equal.
    /// </summary>
    public static StackId FromBlock(int blockRuntimeId) =>
        blockRuntimeId == Blocks.Air ? Empty : new(StackKind.Block, Blocks.NormalizeMergeRuntimeId(blockRuntimeId));

    /// <summary>A stack read back from storage: a block id is normalised as <see cref="FromBlock"/> does (saves may hold a state).</summary>
    public static StackId Of(StackKind kind, int value, int aux = 0, ItemUserData data = default) =>
        kind == StackKind.Block ? FromBlock(value) : new(kind, value, aux, data);

    public static StackId FromItem(int itemNetworkId, int aux = 0, int damage = 0) =>
        new(StackKind.Item, itemNetworkId, aux, new ItemUserData(damage));

    public bool IsBlock => Kind == StackKind.Block;

    public bool IsItem => Kind == StackKind.Item;

    /// <summary>The one empty identity (ADR §188): no kind. Air is not a stack.</summary>
    public static StackId Empty => default;

    public bool IsEmpty => Kind == default;
}

