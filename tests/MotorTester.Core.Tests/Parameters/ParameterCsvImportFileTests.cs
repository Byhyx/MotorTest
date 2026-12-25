using System.Text;
using MotorTester.Core.Parameters;

namespace MotorTester.Core.Tests.Parameters;

public sealed class ParameterCsvImportFileTests
{
    [Fact]
    public void Parse_SupportsHeaderHexAddressSubIndexAndHexValue()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path,
                "地址,值,名称\n0x2002,100,齿轮比分子\n2011:00,0x10,位置比例增益\n2006:00,5,零点偏移值\n",
                Encoding.UTF8);

            var rows = ParameterCsvImportFile.Parse(path);

            Assert.Equal(3, rows.Count);
            Assert.Equal((ushort)0x2002, rows[0].Index);
            Assert.Equal(0, rows[0].SubIndex);
            Assert.Equal("100", rows[0].ValueText);
            Assert.Equal((ushort)0x2011, rows[1].Index);
            Assert.Equal(0, rows[1].SubIndex);
            Assert.Equal("0x10", rows[1].ValueText);
            Assert.Equal((ushort)0x2006, rows[2].Index);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Parse_SupportsOptionalSecondValueColumn_WithFallback()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path,
                "地址,值,值2,名称\n0x2002,100,200,齿轮比分子\n0x2003,5,,齿轮比分母\n",
                Encoding.UTF8);

            var rows = ParameterCsvImportFile.Parse(path);

            Assert.Equal(2, rows.Count);
            Assert.Equal("200", rows[0].ValueText2);
            Assert.Equal("200", rows[0].EffectiveValueText2);
            Assert.Equal("", rows[1].ValueText2);
            Assert.Equal("5", rows[1].EffectiveValueText2);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void TryParseValue_SupportsDecimalAndHex()
    {
        Assert.True(ParameterCsvImportFile.TryParseValue("123", out var dec));
        Assert.Equal(123, dec);
        Assert.True(ParameterCsvImportFile.TryParseValue("0x1A", out var hex));
        Assert.Equal(26, hex);
        Assert.False(ParameterCsvImportFile.TryParseValue("abc", out _));
    }

    [Fact]
    public void Parse_SupportsGb18030WithChineseHeader()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(path, Encoding.GetEncoding("GB18030").GetBytes(
                "地址,值,名称\n200a,48,额定电流\n"));

            var rows = ParameterCsvImportFile.Parse(path);

            Assert.Single(rows);
            Assert.Equal((ushort)0x200A, rows[0].Index);
            Assert.Equal("48", rows[0].ValueText);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
