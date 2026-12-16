using System.Text;
using MotorTester.Core.Parameters;
using MotorTester.Core.Protocols;
using MotorTester.Core.Tests.Fakes;

namespace MotorTester.Core.Tests.Firmware;

public class MotorParamImportServiceTests
{
    private static readonly byte[] LoadBytes = [0x6C, 0x6F, 0x61, 0x64];
    private static readonly byte[] SaveBytes = [0x73, 0x61, 0x76, 0x65];

    private static ParameterDefinition Def(ushort index, ParameterDataType type) => new()
    {
        Index = index,
        SubIndex = 0,
        Name = $"0x{index:X4}",
        DataType = type
    };

    [Fact]
    public void ParseCsv_Supports_Gb18030_With_Header()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        const string content = "地址,值,名称\n2002,1,齿轮比分子\n200a,48,额定电流\n202e,2,同步帧超时系数\n";
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(path, Encoding.GetEncoding("GB18030").GetBytes(content));

            var entries = MotorParamFileResolver.ParseCsv(path);

            Assert.Equal(3, entries.Count);
            Assert.Equal((ushort)0x2002, entries[0].Index);
            Assert.Equal(1, entries[0].Value);
            Assert.Equal((ushort)0x200A, entries[1].Index);
            Assert.Equal(48, entries[1].Value);
            Assert.Equal("额定电流", entries[1].Name);
            Assert.Equal((ushort)0x202E, entries[2].Index);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ResolveForStation_Matches_Station_Suffix_And_Ratio_Folder()
    {
        var root = Path.Combine(Path.GetTempPath(), "motortester_" + Guid.NewGuid().ToString("N"));
        try
        {
            var group1 = Path.Combine(root, "站ID-1-7");
            var ratio81 = Path.Combine(group1, "HJM52-81比");
            var group2 = Path.Combine(root, "站ID-8-14");
            Directory.CreateDirectory(ratio81);
            Directory.CreateDirectory(group2);

            File.WriteAllText(Path.Combine(group1, "HJM60-J1.csv"), "");
            File.WriteAllText(Path.Combine(group1, "HJM60-J10.csv"), "");
            File.WriteAllText(Path.Combine(ratio81, "HJM52-81-J5.csv"), "");

            var resolver = new MotorParamFileResolver(root);

            Assert.EndsWith("HJM60-J1.csv", resolver.ResolveForStation(1, "HJM52-81比").MatchedFilePath);
            Assert.EndsWith("HJM52-81-J5.csv", resolver.ResolveForStation(5, "HJM52-81比").MatchedFilePath);
            Assert.Equal(ratio81, resolver.ResolveForStation(5, "HJM52-81比").DefaultDirectory);
            Assert.Equal(group1, resolver.ResolveForStation(1, "HJM52-81比").DefaultDirectory);
            Assert.Contains("HJM52-81比", resolver.GetReductionRatios());
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Direction_Clear_Sends_Expected_Frames_For_Forward_And_Reverse()
    {
        var sdo = new FakeSdoClient();
        var service = new MotorParamImportService(sdo);

        var reverse = await service.SendDirectionClearAsync([1, 2], MotorDirection.Reverse);
        Assert.All(reverse, r => Assert.True(r.Success));

        var node1 = sdo.Writes.Where(w => w.NodeId == 1).ToList();
        Assert.Equal(2, node1.Count);
        Assert.Equal(new OdAddress(0x2001, 0x00), node1[0].Address);
        Assert.Equal(new byte[] { 0x01 }, node1[0].Data);
        Assert.Equal(new OdAddress(0x1011, 0x04), node1[1].Address);
        Assert.Equal(LoadBytes, node1[1].Data);

        sdo.Writes.Clear();
        var forward = await service.SendDirectionClearAsync([1], MotorDirection.Forward);
        Assert.True(forward[0].Success);
        Assert.Equal(new byte[] { 0x00 }, sdo.Writes[0].Data);
        Assert.Equal(new OdAddress(0x1011, 0x01), sdo.Writes[1].Address);
        Assert.Equal(LoadBytes, sdo.Writes[1].Data);
    }

    [Fact]
    public async Task Import_Writes_Deferred_Parameters_Last_Then_Saves_Eeprom_With_Correct_Widths()
    {
        var sdo = new FakeSdoClient();
        var definitions = new Dictionary<(ushort, byte), ParameterDefinition>
        {
            [(0x2002, 0)] = Def(0x2002, ParameterDataType.UInt32),
            [(0x200A, 0)] = Def(0x200A, ParameterDataType.UInt16),
            [(0x2026, 0)] = Def(0x2026, ParameterDataType.UInt8),
            [(0x2027, 0)] = Def(0x2027, ParameterDataType.UInt16),
        };
        var service = new MotorParamImportService(sdo,
            (index, sub) => definitions.TryGetValue((index, sub), out var d) ? d : null);

        var path = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(path,
                "地址,值,名称\n2026,5,从站号\n2002,1,齿轮比分子\n2027,1031,通信波特率\n200a,48,额定电流\n");

            var result = await service.ImportSingleAsync(1, path);

            Assert.True(result.Success);
            Assert.Equal(5, sdo.Writes.Count);

            Assert.Equal((ushort)0x2002, sdo.Writes[0].Address.Index);
            Assert.Equal(4, sdo.Writes[0].Data.Length);
            Assert.Equal((ushort)0x200A, sdo.Writes[1].Address.Index);
            Assert.Equal(2, sdo.Writes[1].Data.Length);
            Assert.Equal((ushort)0x2026, sdo.Writes[2].Address.Index);
            Assert.Equal(1, sdo.Writes[2].Data.Length);
            Assert.Equal((ushort)0x2027, sdo.Writes[3].Address.Index);
            Assert.Equal((ushort)0x1010, sdo.Writes[4].Address.Index);
            Assert.Equal((byte)0x01, sdo.Writes[4].Address.SubIndex);
            Assert.Equal(SaveBytes, sdo.Writes[4].Data);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task ImportBatch_Imports_Each_Node_Independently()
    {
        var sdo = new FakeSdoClient();
        var definitions = new Dictionary<(ushort, byte), ParameterDefinition>
        {
            [(0x200A, 0)] = Def(0x200A, ParameterDataType.UInt16),
        };
        var service = new MotorParamImportService(sdo,
            (index, sub) => definitions.TryGetValue((index, sub), out var d) ? d : null);

        var path = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(path, "地址,值,名称\n200a,48,额定电流\n");

            var results = await service.ImportBatchAsync([(1, path), (2, path)]);

            Assert.All(results, r => Assert.True(r.Success));
            foreach (var nodeId in new byte[] { 1, 2 })
            {
                var writes = sdo.Writes.Where(w => w.NodeId == nodeId).ToList();
                Assert.Equal(2, writes.Count);
                Assert.Equal((ushort)0x200A, writes[0].Address.Index);
                Assert.Equal((ushort)0x1010, writes[1].Address.Index);
            }
        }
        finally
        {
            File.Delete(path);
        }
    }
}
