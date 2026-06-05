using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MotorTester.Core.Protocols;
using MotorTester.Core.TestSequence;

namespace MotorTester.Wpf.ViewModels;

public partial class LoadSequenceStepEditorItem : ObservableObject
{
    [ObservableProperty] private int _stepIndex;
    [ObservableProperty] private TestMode? _mode;
    [ObservableProperty] private byte _slaveId = 2;
    [ObservableProperty] private string _registerText = "0x1E00";
    [ObservableProperty] private string _valueText = "";
    [ObservableProperty] private string _targetTorqueNmText = "";
    [ObservableProperty] private double _durationHours = 0.1;
    [ObservableProperty] private string _description = "";

    [ObservableProperty] private string _velocityRpmText = "";
    [ObservableProperty] private VelocityMotionMode? _velocityMotionMode;
    [ObservableProperty] private string _velocityForwardSecondsText = "";
    [ObservableProperty] private string _velocityReverseSecondsText = "";
    [ObservableProperty] private string _velocityStopMsText = "";
    [ObservableProperty] private string _velocityAccelMsText = "";
    [ObservableProperty] private string _velocityDecelMsText = "";

    [ObservableProperty] private string _positionAText = "";
    [ObservableProperty] private string _positionBText = "";
    [ObservableProperty] private string _positionWindowText = "";
    [ObservableProperty] private string _profileVelocityText = "";
    [ObservableProperty] private string _accelMsText = "";
    [ObservableProperty] private string _decelMsText = "";

    [ObservableProperty] private string _motorTargetTorqueText = "";
    [ObservableProperty] private string _motorTorqueMaxSpeedText = "";
    [ObservableProperty] private string _motorTorqueRampMsText = "";

    public string ModeText => Mode?.ToString() ?? "Global";

    partial void OnModeChanged(TestMode? value)
        => OnPropertyChanged(nameof(ModeText));

    public static LoadSequenceStepEditorItem FromLoadStep(LoadSequenceStep step)
        => new()
        {
            StepIndex = step.StepIndex,
            Mode = step.Mode,
            SlaveId = step.SlaveId,
            RegisterText = $"0x{step.Register:X4}",
            ValueText = step.Value.ToString(CultureInfo.InvariantCulture),
            TargetTorqueNmText = FormatNullableDouble(step.TargetTorqueNm),
            DurationHours = step.DurationHours,
            Description = step.Description,
            VelocityRpmText = FormatNullableInt(step.VelocityRpm),
            VelocityMotionMode = step.VelocityMotionMode,
            VelocityForwardSecondsText = FormatNullableDouble(step.VelocityForwardSeconds),
            VelocityReverseSecondsText = FormatNullableDouble(step.VelocityReverseSeconds),
            VelocityStopMsText = FormatNullableInt(step.VelocityStopMs),
            VelocityAccelMsText = FormatNullableInt(step.VelocityAccelMs),
            VelocityDecelMsText = FormatNullableInt(step.VelocityDecelMs),
            PositionAText = FormatNullableInt(step.PositionA),
            PositionBText = FormatNullableInt(step.PositionB),
            PositionWindowText = FormatNullableInt(step.PositionWindow),
            ProfileVelocityText = FormatNullableInt(step.ProfileVelocity),
            AccelMsText = FormatNullableInt(step.AccelMs),
            DecelMsText = FormatNullableInt(step.DecelMs),
            MotorTargetTorqueText = FormatNullableInt(step.MotorTargetTorque),
            MotorTorqueMaxSpeedText = FormatNullableInt(step.MotorTorqueMaxSpeed),
            MotorTorqueRampMsText = FormatNullableInt(step.MotorTorqueRampMs),
        };

    public LoadSequenceStepEditorItem Clone()
        => new()
        {
            StepIndex = StepIndex,
            Mode = Mode,
            SlaveId = SlaveId,
            RegisterText = RegisterText,
            ValueText = ValueText,
            TargetTorqueNmText = TargetTorqueNmText,
            DurationHours = DurationHours,
            Description = Description,
            VelocityRpmText = VelocityRpmText,
            VelocityMotionMode = VelocityMotionMode,
            VelocityForwardSecondsText = VelocityForwardSecondsText,
            VelocityReverseSecondsText = VelocityReverseSecondsText,
            VelocityStopMsText = VelocityStopMsText,
            VelocityAccelMsText = VelocityAccelMsText,
            VelocityDecelMsText = VelocityDecelMsText,
            PositionAText = PositionAText,
            PositionBText = PositionBText,
            PositionWindowText = PositionWindowText,
            ProfileVelocityText = ProfileVelocityText,
            AccelMsText = AccelMsText,
            DecelMsText = DecelMsText,
            MotorTargetTorqueText = MotorTargetTorqueText,
            MotorTorqueMaxSpeedText = MotorTorqueMaxSpeedText,
            MotorTorqueRampMsText = MotorTorqueRampMsText,
        };

    private static string FormatNullableInt(int? value)
        => value.HasValue ? value.Value.ToString(CultureInfo.InvariantCulture) : string.Empty;

    private static string FormatNullableDouble(double? value)
        => value.HasValue ? value.Value.ToString("G17", CultureInfo.InvariantCulture) : string.Empty;
}

public partial class LoadSequenceConfigViewModel : ObservableObject
{
    private readonly byte _defaultSlaveId;
    private readonly ushort _defaultRegister;

    public ObservableCollection<LoadSequenceStepEditorItem> Steps { get; } = [];

    [ObservableProperty] private LoadSequenceStepEditorItem? _selectedStep;

    public bool HasSelectedStep => SelectedStep is not null;

    public LoadSequenceConfigViewModel(
        IEnumerable<LoadSequenceStep> initialSteps,
        byte defaultSlaveId,
        ushort defaultRegister)
    {
        _defaultSlaveId = defaultSlaveId == 0 ? (byte)2 : defaultSlaveId;
        _defaultRegister = defaultRegister == 0 ? (ushort)0x1E00 : defaultRegister;

        foreach (var step in initialSteps)
            Steps.Add(LoadSequenceStepEditorItem.FromLoadStep(step));

        if (Steps.Count == 0)
            Steps.Add(CreateDefaultStep(1));

        RenumberSteps();
        SelectedStep = Steps[0];
        NotifyCommandStateChanged();
    }

    partial void OnSelectedStepChanged(LoadSequenceStepEditorItem? value)
    {
        OnPropertyChanged(nameof(HasSelectedStep));
        NotifyCommandStateChanged();
    }

    [RelayCommand]
    private void AddStep()
    {
        var step = CreateDefaultStep(Steps.Count + 1);
        Steps.Add(step);
        RenumberSteps();
        SelectedStep = step;
        NotifyCommandStateChanged();
    }

    [RelayCommand(CanExecute = nameof(CanEditSelectedStep))]
    private void CloneSelectedStep()
    {
        if (SelectedStep is null)
            return;

        var index = Steps.IndexOf(SelectedStep);
        var cloned = SelectedStep.Clone();
        cloned.StepIndex = index + 2;
        Steps.Insert(index + 1, cloned);
        RenumberSteps();
        SelectedStep = cloned;
        NotifyCommandStateChanged();
    }

    [RelayCommand(CanExecute = nameof(CanEditSelectedStep))]
    private void RemoveSelectedStep()
    {
        if (SelectedStep is null)
            return;

        var index = Steps.IndexOf(SelectedStep);
        Steps.Remove(SelectedStep);
        if (Steps.Count == 0)
            Steps.Add(CreateDefaultStep(1));

        RenumberSteps();
        var nextIndex = Math.Clamp(index, 0, Steps.Count - 1);
        SelectedStep = Steps[nextIndex];
        NotifyCommandStateChanged();
    }

    [RelayCommand(CanExecute = nameof(CanMoveSelectedStepUp))]
    private void MoveSelectedStepUp()
    {
        if (SelectedStep is null)
            return;

        var index = Steps.IndexOf(SelectedStep);
        if (index <= 0)
            return;

        Steps.Move(index, index - 1);
        RenumberSteps();
        NotifyCommandStateChanged();
    }

    [RelayCommand(CanExecute = nameof(CanMoveSelectedStepDown))]
    private void MoveSelectedStepDown()
    {
        if (SelectedStep is null)
            return;

        var index = Steps.IndexOf(SelectedStep);
        if (index < 0 || index >= Steps.Count - 1)
            return;

        Steps.Move(index, index + 1);
        RenumberSteps();
        NotifyCommandStateChanged();
    }

    public bool TryBuildLoadSteps(out List<LoadSequenceStep> steps, out string errorMessage)
    {
        steps = [];
        errorMessage = string.Empty;

        if (Steps.Count == 0)
        {
            errorMessage = "请至少配置 1 个步骤。";
            return false;
        }

        try
        {
            for (var i = 0; i < Steps.Count; i++)
            {
                var stepIndex = i + 1;
                steps.Add(BuildStep(Steps[i], stepIndex));
            }

            return true;
        }
        catch (Exception ex)
        {
            errorMessage = ex.Message;
            return false;
        }
    }

    public bool TryExportCsv(string path, out string errorMessage)
    {
        errorMessage = string.Empty;
        if (!TryBuildLoadSteps(out var steps, out errorMessage))
            return false;

        try
        {
            LoadSequenceParser.SaveCsv(path, steps);
            return true;
        }
        catch (Exception ex)
        {
            errorMessage = ex.Message;
            return false;
        }
    }

    private LoadSequenceStep BuildStep(LoadSequenceStepEditorItem editor, int stepIndex)
    {
        var durationHours = editor.DurationHours;
        if (double.IsNaN(durationHours) || double.IsInfinity(durationHours) || durationHours <= 0)
            throw new FormatException($"步骤 {stepIndex}：DurationH 必须大于 0。");

        var register = ParseUshort(editor.RegisterText, stepIndex, "Register");
        var valueText = editor.ValueText.Trim();
        var targetTorqueText = editor.TargetTorqueNmText.Trim();
        var hasValue = !string.IsNullOrWhiteSpace(valueText);
        var hasTargetTorque = !string.IsNullOrWhiteSpace(targetTorqueText);
        if (!hasValue && !hasTargetTorque)
            throw new FormatException($"步骤 {stepIndex}：Value / TargetTorqueNm 至少填写一个。");

        var value = hasValue ? ParseUshort(valueText, stepIndex, "Value") : (ushort)0;
        double? targetTorqueNm = hasTargetTorque
            ? ParseDouble(targetTorqueText, stepIndex, "TargetTorqueNm")
            : null;

        return new LoadSequenceStep
        {
            StepIndex = stepIndex,
            Mode = editor.Mode,
            SlaveId = editor.SlaveId,
            Register = register,
            Value = value,
            TargetTorqueNm = targetTorqueNm,
            DurationHours = durationHours,
            Description = editor.Description.Trim(),
            VelocityRpm = ParseNullableInt(editor.VelocityRpmText, stepIndex, "VelocityRpm"),
            VelocityMotionMode = editor.VelocityMotionMode,
            VelocityForwardSeconds = ParseNullableNonNegativeDouble(editor.VelocityForwardSecondsText, stepIndex, "VelocityForwardSeconds"),
            VelocityReverseSeconds = ParseNullableNonNegativeDouble(editor.VelocityReverseSecondsText, stepIndex, "VelocityReverseSeconds"),
            VelocityStopMs = ParseNullableNonNegativeInt(editor.VelocityStopMsText, stepIndex, "VelocityStopMs"),
            VelocityAccelMs = ParseNullableNonNegativeInt(editor.VelocityAccelMsText, stepIndex, "VelocityAccelMs"),
            VelocityDecelMs = ParseNullableNonNegativeInt(editor.VelocityDecelMsText, stepIndex, "VelocityDecelMs"),
            PositionA = ParseNullableInt(editor.PositionAText, stepIndex, "PositionA"),
            PositionB = ParseNullableInt(editor.PositionBText, stepIndex, "PositionB"),
            PositionWindow = ParseNullableNonNegativeInt(editor.PositionWindowText, stepIndex, "PositionWindow"),
            ProfileVelocity = ParseNullableNonNegativeInt(editor.ProfileVelocityText, stepIndex, "ProfileVelocity"),
            AccelMs = ParseNullableNonNegativeInt(editor.AccelMsText, stepIndex, "AccelMs"),
            DecelMs = ParseNullableNonNegativeInt(editor.DecelMsText, stepIndex, "DecelMs"),
            MotorTargetTorque = ParseNullableInt(editor.MotorTargetTorqueText, stepIndex, "MotorTargetTorque"),
            MotorTorqueMaxSpeed = ParseNullableNonNegativeInt(editor.MotorTorqueMaxSpeedText, stepIndex, "MotorTorqueMaxSpeed"),
            MotorTorqueRampMs = ParseNullableNonNegativeInt(editor.MotorTorqueRampMsText, stepIndex, "MotorTorqueRampMs"),
        };
    }

    private void RenumberSteps()
    {
        for (var i = 0; i < Steps.Count; i++)
            Steps[i].StepIndex = i + 1;
    }

    private LoadSequenceStepEditorItem CreateDefaultStep(int stepIndex)
        => new()
        {
            StepIndex = stepIndex,
            Mode = TestMode.Velocity,
            SlaveId = _defaultSlaveId,
            RegisterText = $"0x{_defaultRegister:X4}",
            ValueText = "0",
            DurationHours = 0.1,
            VelocityMotionMode = VelocityMotionMode.Bidirectional,
            VelocityRpmText = "100",
            VelocityForwardSecondsText = "1.0",
            VelocityReverseSecondsText = "1.0",
            VelocityStopMsText = "300",
            VelocityAccelMsText = "200",
            VelocityDecelMsText = "200",
        };

    private bool CanEditSelectedStep() => SelectedStep is not null;

    private bool CanMoveSelectedStepUp()
    {
        if (SelectedStep is null)
            return false;
        return Steps.IndexOf(SelectedStep) > 0;
    }

    private bool CanMoveSelectedStepDown()
    {
        if (SelectedStep is null)
            return false;
        var index = Steps.IndexOf(SelectedStep);
        return index >= 0 && index < Steps.Count - 1;
    }

    private void NotifyCommandStateChanged()
    {
        CloneSelectedStepCommand.NotifyCanExecuteChanged();
        RemoveSelectedStepCommand.NotifyCanExecuteChanged();
        MoveSelectedStepUpCommand.NotifyCanExecuteChanged();
        MoveSelectedStepDownCommand.NotifyCanExecuteChanged();
    }

    private static int? ParseNullableInt(string text, int stepIndex, string fieldName)
    {
        var input = text.Trim();
        if (string.IsNullOrWhiteSpace(input))
            return null;

        if (int.TryParse(input, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
            return value;
        throw new FormatException($"步骤 {stepIndex}：{fieldName} 不是有效整数（{text}）。");
    }

    private static int? ParseNullableNonNegativeInt(string text, int stepIndex, string fieldName)
    {
        var value = ParseNullableInt(text, stepIndex, fieldName);
        if (value.HasValue && value.Value < 0)
            throw new FormatException($"步骤 {stepIndex}：{fieldName} 不能为负数（{text}）。");
        return value;
    }

    private static double? ParseNullableDouble(string text, int stepIndex, string fieldName)
    {
        var input = text.Trim();
        if (string.IsNullOrWhiteSpace(input))
            return null;

        if (double.TryParse(input, NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
            return value;
        throw new FormatException($"步骤 {stepIndex}：{fieldName} 不是有效数字（{text}）。");
    }

    private static double? ParseNullableNonNegativeDouble(string text, int stepIndex, string fieldName)
    {
        var value = ParseNullableDouble(text, stepIndex, fieldName);
        if (value.HasValue && value.Value < 0)
            throw new FormatException($"步骤 {stepIndex}：{fieldName} 不能为负数（{text}）。");
        return value;
    }

    private static double ParseDouble(string text, int stepIndex, string fieldName)
    {
        var input = text.Trim();
        if (double.TryParse(input, NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
            return value;
        throw new FormatException($"步骤 {stepIndex}：{fieldName} 不是有效数字（{text}）。");
    }

    private static ushort ParseUshort(string text, int stepIndex, string fieldName)
    {
        var input = text.Trim();
        try
        {
            if (input.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
                return ushort.Parse(input[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            return ushort.Parse(input, NumberStyles.Integer, CultureInfo.InvariantCulture);
        }
        catch (Exception ex) when (ex is FormatException or OverflowException)
        {
            throw new FormatException($"步骤 {stepIndex}：{fieldName} 不是有效的 16 位无符号数（{text}）。");
        }
    }
}
