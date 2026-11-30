using Zenith.Binary;

namespace Zenith.Packets;

/// <summary>One voxel shape: the cell grid size, one byte per cell, and the grid's plane coordinates on each axis.</summary>
sealed record VoxelShape(byte SizeX, byte SizeY, byte SizeZ, byte[] Storage, float[] XCoordinates, float[] YCoordinates, float[] ZCoordinates);

readonly record struct VoxelShapeName(string Name, ushort Handle);

/// <summary>
/// VoxelShapes (0x151): the shapes the client uses for block collision and selection, and the names that index them. Must be sent
/// before StartGame (ADR §185).
/// </summary>
sealed class VoxelShapesPacket : DataPacket, IEncodable, IDecodable
{
    public override int Id => (int)ProtocolInfo.VOXEL_SHAPES_PACKET;

    public VoxelShape[] Shapes { get; set; } = [];
    public VoxelShapeName[] Names { get; set; } = [];
    public ushort CustomShapeCount { get; set; }

    public Span<byte> Encode()
    {
        var w = new BinaryStream();
        w.WriteUnsignedVarInt(Id);
        w.WriteUnsignedVarInt(Shapes.Length);
        foreach (var s in Shapes)
        {
            w.WriteByte(s.SizeX); w.WriteByte(s.SizeY); w.WriteByte(s.SizeZ);
            w.WriteUnsignedVarInt(s.Storage.Length);
            w.Write(s.Storage);
            JoinWire.Floats(ref w, s.XCoordinates); JoinWire.Floats(ref w, s.YCoordinates); JoinWire.Floats(ref w, s.ZCoordinates);
        }
        w.WriteUnsignedVarInt(Names.Length);
        foreach (var n in Names) { w.WriteVarString(n.Name); w.WriteUShort(n.Handle, BinaryStream.Endianess.Little); }
        w.WriteUShort(CustomShapeCount, BinaryStream.Endianess.Little);
        return w.GetBufferDisposing();
    }

    public void Decode(ref BinaryStream r)
    {
        var shapes = new VoxelShape[r.ReadUnsignedVarInt()];
        for (var i = 0; i < shapes.Length; i++)
        {
            var x = r.ReadByte(); var y = r.ReadByte(); var z = r.ReadByte();
            var storage = r.ReadSpan(r.ReadUnsignedVarInt()).ToArray();
            shapes[i] = new VoxelShape(x, y, z, storage, JoinWire.ReadFloats(ref r), JoinWire.ReadFloats(ref r), JoinWire.ReadFloats(ref r));
        }
        var names = new VoxelShapeName[r.ReadUnsignedVarInt()];
        for (var i = 0; i < names.Length; i++) names[i] = new VoxelShapeName(r.ReadVarString(), r.ReadUShort(BinaryStream.Endianess.Little));
        Shapes = shapes;
        Names = names;
        CustomShapeCount = r.ReadUShort(BinaryStream.Endianess.Little);
    }
}
