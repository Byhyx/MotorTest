using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using OxyPlot;
using OxyPlot.Axes;
using OxyPlot.Series;

namespace MotorTester.Wpf.ViewModels;

public sealed partial class DynamometerCalibrationMonitorViewModel : ObservableObject
{
    private readonly LineSeries _avgSeries;
    private readonly LineSeries _minSeries;
    private readonly LineSeries _maxSeries;

    [ObservableProperty] private string _windowTitle;
    [ObservableProperty] private string _statusText;
    [ObservableProperty] private int _completedSteps;
    [ObservableProperty] private bool _isCompleted;

    public int SessionId { get; }
    public int TotalSteps { get; }
    public ObservableCollection<DynamometerCalibrationRowItem> Rows { get; } = [];
    public PlotModel PlotModel { get; }

    public DynamometerCalibrationMonitorViewModel(DynamometerCalibrationSessionStarted session)
    {
        SessionId = session.SessionId;
        TotalSteps = session.MaxStep + 1;
        WindowTitle = $"Calibration Monitor - Session #{session.SessionId}";
        StatusText = $"Running, target steps: 0~{session.MaxStep}, samples per step: {session.SampleCount}";

        PlotModel = new PlotModel { Title = "Per-step Torque Feedback (Nm)" };
        PlotModel.Axes.Add(new LinearAxis { Position = AxisPosition.Bottom, Title = "Step", MinimumPadding = 0.02, MaximumPadding = 0.02 });
        PlotModel.Axes.Add(new LinearAxis { Position = AxisPosition.Left, Title = "Torque (Nm)" });

        _avgSeries = new LineSeries { Title = "Average", Color = OxyColors.DodgerBlue, MarkerType = MarkerType.Circle, MarkerSize = 3 };
        _minSeries = new LineSeries { Title = "Min", Color = OxyColors.SeaGreen, StrokeThickness = 1.5 };
        _maxSeries = new LineSeries { Title = "Max", Color = OxyColors.OrangeRed, StrokeThickness = 1.5 };

        PlotModel.Series.Add(_avgSeries);
        PlotModel.Series.Add(_minSeries);
        PlotModel.Series.Add(_maxSeries);
    }

    public void AddStep(DynamometerCalibrationStepSample sample)
    {
        var row = new DynamometerCalibrationRowItem
        {
            Step = sample.Step,
            WriteValue = sample.WriteValue,
            RegisterReadbackValue = sample.RegisterReadbackValue,
            TorqueAverageNm = sample.TorqueAverageNm,
            TorqueMinNm = sample.TorqueMinNm,
            TorqueMaxNm = sample.TorqueMaxNm,
            SampleCount = sample.SampleCount,
            SampledAt = sample.SampledAt,
            ErrorMessage = sample.ErrorMessage ?? string.Empty
        };
        Rows.Add(row);

        if (string.IsNullOrWhiteSpace(sample.ErrorMessage))
        {
            _avgSeries.Points.Add(new DataPoint(sample.Step, sample.TorqueAverageNm));
            _minSeries.Points.Add(new DataPoint(sample.Step, sample.TorqueMinNm));
            _maxSeries.Points.Add(new DataPoint(sample.Step, sample.TorqueMaxNm));
            CompletedSteps++;
            StatusText = $"Running: {CompletedSteps}/{TotalSteps}";
            PlotModel.InvalidatePlot(true);
        }
        else
        {
            StatusText = $"Step {sample.Step} failed: {sample.ErrorMessage}";
        }
    }

    public void Complete(DynamometerCalibrationSessionCompleted completed)
    {
        IsCompleted = true;
        StatusText = completed.Message;
    }
}

public sealed class DynamometerCalibrationRowItem
{
    public int Step { get; init; }
    public ushort WriteValue { get; init; }
    public ushort? RegisterReadbackValue { get; init; }
    public double TorqueAverageNm { get; init; }
    public double TorqueMinNm { get; init; }
    public double TorqueMaxNm { get; init; }
    public int SampleCount { get; init; }
    public DateTime SampledAt { get; init; }
    public string ErrorMessage { get; init; } = string.Empty;
}
