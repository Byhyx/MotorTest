namespace MotorTester.Wpf.ViewModels;

public readonly record struct DynamometerCalibrationSessionStarted(
    int SessionId,
    DateTime StartedAt,
    int MaxStep,
    int SampleCount,
    int SampleGapMs,
    int SettleDelayMs);

public readonly record struct DynamometerCalibrationStepSample(
    int SessionId,
    int Step,
    ushort WriteValue,
    ushort? RegisterReadbackValue,
    double TorqueAverageNm,
    double TorqueMinNm,
    double TorqueMaxNm,
    int SampleCount,
    DateTime SampledAt,
    string? ErrorMessage);

public readonly record struct DynamometerCalibrationSessionCompleted(
    int SessionId,
    bool Success,
    string Message,
    DateTime FinishedAt);
