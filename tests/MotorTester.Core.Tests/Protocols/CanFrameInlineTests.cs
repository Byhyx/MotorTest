using MotorTester.Core.Protocols;

namespace MotorTester.Core.Tests.Protocols;

public class CanFrameInlineTests
{
    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    [InlineData(6)]
    [InlineData(8)]
    public void Constructor_Preserves_DataLength_For_Non8_Frames(int len)
    {
        var src = Enumerable.Range(1, len).Select(i => (byte)i).ToArray();
        var frame = new CanFrame(0x123, src);

        Assert.Equal(len, frame.DataLength);
        for (var i = 0; i < len; i++)
            Assert.Equal(src[i], frame.GetByte(i));
    }

    [Fact]
    public void Constructor_Rejects_Length_Greater_Than_8()
    {
        var src = Enumerable.Range(0, 9).Select(i => (byte)i).ToArray();
        Assert.Throws<ArgumentOutOfRangeException>(() => new CanFrame(0x123, src));
    }

    [Fact]
    public void ToArray_Returns_Only_Effective_DataLength()
    {
        var frame = new CanFrame(0x200, new byte[] { 0x11, 0x22, 0x33, 0x44 });
        Assert.Equal(new byte[] { 0x11, 0x22, 0x33, 0x44 }, frame.ToArray());
    }

    [Fact]
    public void CopyTo_Copies_Only_Effective_Length()
    {
        var frame = new CanFrame(0x202, new byte[] { 0x10, 0x20, 0x30 });
        Span<byte> buffer = stackalloc byte[8];
        buffer.Fill(0xFF);

        frame.CopyTo(buffer);

        Assert.Equal((byte)0x10, buffer[0]);
        Assert.Equal((byte)0x20, buffer[1]);
        Assert.Equal((byte)0x30, buffer[2]);
        Assert.Equal((byte)0xFF, buffer[3]);
        Assert.Equal((byte)0xFF, buffer[7]);
    }

    [Fact]
    public void CopyTo_Throws_When_Destination_TooSmall()
    {
        var frame = new CanFrame(0x203, new byte[] { 0x01, 0x02, 0x03, 0x04 });
        var buffer = new byte[3];

        Assert.Throws<ArgumentException>(() => frame.CopyTo(buffer));
    }
}
