namespace MotorTester.Core.Protocols;

public readonly record struct CanFrame
{
    public uint Id { get; }
    public bool IsExtended { get; }
    public bool IsRemote { get; }
    public int DataLength => _dataLength;

    private readonly byte _dataLength;
    private readonly ulong _payload;

    public CanFrame(uint id, byte[] data, bool isExtended = false, bool isRemote = false)
        : this(id, data is null ? ReadOnlySpan<byte>.Empty : data.AsSpan(), isExtended, isRemote)
    {
    }

    public CanFrame(uint id, ReadOnlySpan<byte> data, bool isExtended = false, bool isRemote = false)
    {
        if ((uint)data.Length > 8)
            throw new ArgumentOutOfRangeException(nameof(data), "CAN payload length must be 0..8.");

        Id = id;
        IsExtended = isExtended;
        IsRemote = isRemote;
        _dataLength = (byte)data.Length;

        ulong payload = 0;
        for (var i = 0; i < data.Length; i++)
            payload |= (ulong)data[i] << (i * 8);

        _payload = payload;
    }

    public byte GetByte(int index)
    {
        if ((uint)index >= _dataLength)
            throw new ArgumentOutOfRangeException(nameof(index));

        return (byte)((_payload >> (index * 8)) & 0xFF);
    }

    public void CopyTo(Span<byte> destination)
    {
        if (destination.Length < _dataLength)
            throw new ArgumentException("Destination too small.", nameof(destination));

        for (var i = 0; i < _dataLength; i++)
            destination[i] = (byte)((_payload >> (i * 8)) & 0xFF);
    }

    public byte[] ToArray()
    {
        var result = new byte[_dataLength];
        CopyTo(result);
        return result;
    }

    public byte[] Data => ToArray();
}
