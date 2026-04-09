namespace MotorTester.Core.Safety;

public enum ThresholdDirection
{
    Above,
    Below
}

/// <summary>阈值超限结果。</summary>
public sealed record ThresholdViolation(
    string Type,
    string DisplayName,
    double Value,
    double Threshold,
    ThresholdDirection Direction)
{
    public string Message => Direction == ThresholdDirection.Below
        ? $"{DisplayName}低于阈值: {Value:F1} (阈值: {Threshold:F1})"
        : $"{DisplayName}超限: {Value:F1} (阈值: {Threshold:F1})";

    public string Remark => $"{DisplayName}超限";
}

