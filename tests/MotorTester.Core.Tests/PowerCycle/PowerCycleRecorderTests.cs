using System.Text;
using MotorTester.Core.Abstractions;
using MotorTester.Core.PowerCycle;

namespace MotorTester.Core.Tests.PowerCycle;

public class PowerCycleRecorderTests
{
    [Fact]
    public void Record_ShouldWriteRemarkColumn()
    {
        var path = Path.GetTempFileName();

        try
        {
            var recorder = new PowerCycleRecorder(
                path,
                fields: ["ActualVelocity"],
                compareFields: []);
            try
            {
                recorder.Record(
                    loopIndex: 1,
                    data: new MotorRealtimeData { ActualVelocity = 123 },
                    label: "阈值超限",
                    remark: "电流超限");
                recorder.Flush();
            }
            finally
            {
                recorder.Dispose();
            }

            var lines = File.ReadAllLines(path, Encoding.UTF8);
            Assert.True(lines.Length >= 2);
            Assert.Contains("备注", lines[0]);

            var cols = lines[1].Split(',');
            Assert.Equal("电流超限", cols[3]);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
