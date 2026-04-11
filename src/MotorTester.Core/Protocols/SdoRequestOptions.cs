namespace MotorTester.Core.Protocols;

public enum SdoPriority
{
    Critical = 0,
    High = 1,
    Normal = 2,
    Low = 3,
    Background = 4
}

public readonly record struct SdoRequestOptions(
    SdoPriority Priority = SdoPriority.Normal,
    int MaxQueueDelayMs = 0,
    string? Owner = null)
{
    public static SdoRequestOptions Default => new();
}
