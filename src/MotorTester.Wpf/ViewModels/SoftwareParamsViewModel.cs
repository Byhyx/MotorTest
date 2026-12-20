using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using MotorTester.Core.Settings;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace MotorTester.Wpf.ViewModels;

public partial class SoftwareParamItem : ObservableObject
{
    public string Section { get; init; } = "";
    public string ParameterName { get; init; } = "";
    public string DisplayName => string.IsNullOrEmpty(Section) ? ParameterName : $"{Section}.{ParameterName}";
    [ObservableProperty] private string _value = "";
    public string Description { get; init; } = "";
    public object? ParentObject { get; init; }
    public PropertyInfo? PropertyInfo { get; init; }
}

public partial class SoftwareParamsViewModel : ObservableObject
{
    private static readonly ISerializer YamlSerializer = new SerializerBuilder()
        .WithNamingConvention(PascalCaseNamingConvention.Instance)
        .Build();

    private static readonly IDeserializer YamlDeserializer = new DeserializerBuilder()
        .WithNamingConvention(PascalCaseNamingConvention.Instance)
        .IgnoreUnmatchedProperties()
        .Build();

    private readonly ISettingsService _settings;
    private readonly INodeWorkspaceManager _workspaceManager;

    /// <summary>软件参数页仅展示内部运行参数，业务默认项与界面偏好由对应页面维护。</summary>
    private static readonly HashSet<string> VisibleTopLevelSections = new(StringComparer.Ordinal)
    {
        nameof(AppSettings.Protocol),
        nameof(AppSettings.SdoTelemetry),
        nameof(AppSettings.Mileage),
        nameof(AppSettings.ProtocolTimings)
    };

    public ObservableCollection<SoftwareParamItem> Parameters { get; } = [];

    [ObservableProperty] private string _statusText = "";

    public SoftwareParamsViewModel(
        ISettingsService settings,
        INodeWorkspaceManager workspaceManager)
    {
        _settings = settings;
        _workspaceManager = workspaceManager;
        PopulateFromAppSettings(settings.Current);
    }

    private void PopulateFromAppSettings(AppSettings appSettings)
    {
        Parameters.Clear();
        var items = new List<SoftwareParamItem>();
        FlattenObject(appSettings, "", items);
        foreach (var item in items.OrderBy(i => i.DisplayName))
            Parameters.Add(item);
    }

    private void FlattenObject(object obj, string prefix, List<SoftwareParamItem> items)
    {
        foreach (var prop in obj.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (!prop.CanRead || !prop.CanWrite) continue;
            if (string.IsNullOrEmpty(prefix) && !VisibleTopLevelSections.Contains(prop.Name)) continue;

            var value = prop.GetValue(obj);
            var type = prop.PropertyType;
            var fullName = string.IsNullOrEmpty(prefix) ? prop.Name : $"{prefix}.{prop.Name}";

            if (IsLeafType(type))
            {
                var descKey = fullName;
                items.Add(new SoftwareParamItem
                {
                    Section = prefix,
                    ParameterName = prop.Name,
                    Value = value?.ToString() ?? "",
                    Description = GetDescription(descKey),
                    ParentObject = obj,
                    PropertyInfo = prop,
                });
            }
            else if (value is not null && !type.IsGenericType)
            {
                // 递归嵌套对象（如 Peripheral.RelayModule, Peripheral.Dynamometer）
                FlattenObject(value, fullName, items);
            }
            else if (type.IsGenericType)
            {
                // 集合类型：显示只读摘要
                items.Add(new SoftwareParamItem
                {
                    Section = prefix,
                    ParameterName = prop.Name,
                    Value = GetCollectionSummary(value),
                    Description = GetDescription(fullName),
                });
            }
        }
    }

    private static bool IsLeafType(Type type)
    {
        if (type == typeof(string)) return true;
        if (type.IsEnum) return true;
        if (type == typeof(bool)) return true;
        if (type == typeof(byte) || type == typeof(sbyte)) return true;
        if (type == typeof(short) || type == typeof(ushort)) return true;
        if (type == typeof(int) || type == typeof(uint)) return true;
        if (type == typeof(long) || type == typeof(ulong)) return true;
        if (type == typeof(float) || type == typeof(double)) return true;
        return false;
    }

    private static string GetCollectionSummary(object? value)
    {
        if (value is System.Collections.IList list)
            return $"[{list.Count} items]";
        if (value is System.Collections.ICollection col)
            return $"[{col.Count} items]";
        return value?.ToString() ?? "null";
    }

    [RelayCommand]
    private async Task Save()
    {
        try
        {
            foreach (var item in Parameters)
            {
                if (item.PropertyInfo is null || item.ParentObject is null) continue;

                try
                {
                    var converted = ConvertValue(item.Value, item.PropertyInfo.PropertyType);
                    item.PropertyInfo.SetValue(item.ParentObject, converted);
                }
                catch (Exception ex)
                {
                    StatusText = $"保存 '{item.DisplayName}' 失败: {ex.Message}";
                    return;
                }
            }

            await _settings.SaveAsync();
            StatusText = "参数已保存";
        }
        catch (Exception ex)
        {
            StatusText = $"保存失败: {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task ImportConfigAsync()
    {
        var dialog = new OpenFileDialog
        {
            Filter = "YAML 配置文件|*.yaml;*.yml|所有文件|*.*",
            Title = "导入配置"
        };

        if (dialog.ShowDialog() != true)
            return;

        try
        {
            var yaml = await File.ReadAllTextAsync(dialog.FileName, Encoding.UTF8);
            var imported = YamlDeserializer.Deserialize<AppSettings>(yaml) ?? new AppSettings();
            ApplyImportedSettings(imported);
            PopulateFromAppSettings(_settings.Current);
            foreach (var workspace in _workspaceManager.Workspaces)
                workspace.Modbus.ReloadFromSettings();
            await _settings.SaveAsync();
            StatusText = "配置已导入并保存";
            MessageBox.Show("配置已导入并保存。部分页面可能需要重新打开后显示最新值。", "导入成功", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            StatusText = $"导入配置失败: {ex.Message}";
            MessageBox.Show($"导入配置失败: {ex.Message}", "导入失败", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    [RelayCommand]
    private async Task ExportConfigAsync()
    {
        var dialog = new SaveFileDialog
        {
            Filter = "YAML 配置文件|*.yaml|所有文件|*.*",
            Title = "导出配置",
            FileName = "motor_config.yaml"
        };

        if (dialog.ShowDialog() != true)
            return;

        try
        {
            var yaml = YamlSerializer.Serialize(_settings.Current);
            await File.WriteAllTextAsync(dialog.FileName, yaml, Encoding.UTF8);
            StatusText = "配置已导出";
            MessageBox.Show("配置已导出。", "导出成功", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            StatusText = $"导出配置失败: {ex.Message}";
            MessageBox.Show($"导出配置失败: {ex.Message}", "导出失败", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void ApplyImportedSettings(AppSettings imported)
    {
        var current = _settings.Current;
        current.Connection = imported.Connection ?? new();
        current.Protocol = imported.Protocol ?? new();
        current.SdoTelemetry = imported.SdoTelemetry ?? new();
        current.Mileage = imported.Mileage ?? new();
        current.Peripheral = imported.Peripheral ?? new();
        current.Ui = imported.Ui ?? new();
        current.MotorControl = imported.MotorControl ?? new();
        current.MultiNodeLinkage = imported.MultiNodeLinkage ?? new();
        current.ProtocolTimings = imported.ProtocolTimings ?? new();
        current.TpdoMapping = imported.TpdoMapping ?? new();
        current.StallTest = imported.StallTest ?? new();
    }

    private static object? ConvertValue(string value, Type targetType)
    {
        if (targetType == typeof(string))
            return value;
        if (targetType.IsEnum)
            return Enum.Parse(targetType, value);
        if (targetType == typeof(bool))
            return bool.Parse(value);
        if (targetType == typeof(byte))
            return byte.Parse(value, CultureInfo.InvariantCulture);
        if (targetType == typeof(sbyte))
            return sbyte.Parse(value, CultureInfo.InvariantCulture);
        if (targetType == typeof(short))
            return short.Parse(value, CultureInfo.InvariantCulture);
        if (targetType == typeof(ushort))
            return ushort.Parse(value, CultureInfo.InvariantCulture);
        if (targetType == typeof(int))
            return int.Parse(value, CultureInfo.InvariantCulture);
        if (targetType == typeof(uint))
            return uint.Parse(value, CultureInfo.InvariantCulture);
        if (targetType == typeof(long))
            return long.Parse(value, CultureInfo.InvariantCulture);
        if (targetType == typeof(ulong))
            return ulong.Parse(value, CultureInfo.InvariantCulture);
        if (targetType == typeof(float))
            return float.Parse(value, CultureInfo.InvariantCulture);
        if (targetType == typeof(double))
            return double.Parse(value, CultureInfo.InvariantCulture);

        return Convert.ChangeType(value, targetType, CultureInfo.InvariantCulture);
    }

    private static string GetDescription(string key) => key switch
    {
        // Connection
        "Connection.DeviceIndex" => "CAN 设备索引（0=第一个设备）",
        "Connection.Channel" => "CAN 通道号（0 或 1）",
        "Connection.BaudRate" => "CAN 波特率，如 Baud500K / Baud1000K",
        "Connection.ModbusPortName" => "Modbus 串口号，如 COM2",
        "Connection.ModbusBaudRate" => "Modbus 波特率，如 9600 / 115200",

        // Protocol
        "Protocol.SdoTimeoutMs" => "SDO 超时时间（毫秒）",
        "Protocol.SdoMaxConcurrentTransactions" => "SDO 最大并发事务数（1~32）",
        "Protocol.SdoInterFrameGapMs" => "SDO 帧间最小间隔（毫秒）",
        "Protocol.SdoSameNodeGapMs" => "同节点 SDO 帧间最小间隔（毫秒）",
        "Protocol.SdoWriteBurstBeforeRead" => "SDO 连续写后强制读的写次数",
        "Protocol.WatchdogTimeoutMs" => "CANopen 看门狗超时（毫秒）",
        "Protocol.WatchdogMasterId" => "CANopen 看门狗主站 ID",
        "Protocol.DefaultNodeId" => "默认节点 ID",
        "Protocol.DefaultSdoIndex" => "默认 SDO 对象索引",
        "Protocol.DefaultSdoSub" => "默认 SDO 子索引",
        "Protocol.AutoConfigureTpdo" => "启动时自动配置 TPDO 映射",

        // SdoTelemetry
        "SdoTelemetry.FastIntervalMs" => "快速轮询间隔（毫秒），用于速度/位置/电流等",
        "SdoTelemetry.SlowIntervalMs" => "慢速轮询间隔（毫秒），用于温度等",
        "SdoTelemetry.StaleAfterMs" => "数据过期时间（毫秒），超过则视为无效",
        "SdoTelemetry.FastAddresses" => "快速轮询地址列表",
        "SdoTelemetry.SlowAddresses" => "慢速轮询地址列表",

        // Mileage
        "Mileage.WheelDiameterM" => "轮径（米）",
        "Mileage.GearRatio" => "减速比",
        "Mileage.EncoderResolution" => "编码器分辨率（脉冲/转）",

        // Peripheral
        "Peripheral.RelayModule.Enabled" => "继电器模块启用",
        "Peripheral.RelayModule.SlaveId" => "继电器 Modbus 从站 ID",
        "Peripheral.RelayModule.StartRegister" => "继电器起始寄存器地址",
        "Peripheral.RelayModule.Quantity" => "继电器数量",
        "Peripheral.RelayModule.OffValue" => "继电器断开值",
        "Peripheral.RelayModule.OnValue" => "继电器闭合值",
        "Peripheral.RelayModule.OffDelayMs" => "继电器断开延时（毫秒）",
        "Peripheral.Dynamometer.MaxStep" => "测功机最大档位",
        "Peripheral.Dynamometer.RangeMaxNm" => "测功机量程最大值（Nm）",
        "Peripheral.Dynamometer.CalibrationSettleDelayMs" => "测功机校准稳定延时（毫秒）",
        "Peripheral.Dynamometer.TargetTorqueNm" => "测功机目标扭矩（Nm）",
        "Peripheral.Dynamometer.RangeTablePath" => "测功机量程表文件路径",
        "Peripheral.ModbusEnabled" => "Modbus 通信启用",
        "Peripheral.ModbusSlaveId" => "Modbus 从站 ID",
        "Peripheral.DynamometerEnabled" => "测功机启用",
        "Peripheral.SensorEnabled" => "扭矩传感器启用",
        "Peripheral.DynamometerSlaveId" => "测功机 Modbus 从站 ID",
        "Peripheral.SensorSlaveId" => "扭矩传感器 Modbus 从站 ID",
        "Peripheral.DynamometerTorqueRegister" => "测功机扭矩寄存器地址",
        "Peripheral.SensorStartRegister" => "扭矩传感器起始寄存器地址",
        "Peripheral.SensorRegisterCount" => "扭矩传感器寄存器数量",

        // Ui
        "Ui.ChartMaxPoints" => "曲线图最大点数",
        "Ui.LogMaxLines" => "运行日志最大行数",
        "Ui.ChartSampleIntervalMs" => "曲线图采样间隔（毫秒）",
        "Ui.ChartRefreshIntervalMs" => "曲线图刷新间隔（毫秒）",
        "Ui.ChartStatIntervalMs" => "曲线图统计间隔（毫秒）",
        "Ui.ChartAutoFitIntervalMs" => "曲线图自动适配间隔（毫秒）",
        "Ui.ChartPointDensity" => "曲线图点密度",

        // MotorControl
        "MotorControl.TargetVelocity" => "电机控制默认目标速度（RPM）",
        "MotorControl.VelAccelMs" => "电机控制速度模式加速度（ms）",
        "MotorControl.VelDecelMs" => "电机控制速度模式减速度（ms）",
        "MotorControl.VelCycleForwardMs" => "速度循环正转时间（ms）",
        "MotorControl.VelCycleReverseMs" => "速度循环反转时间（ms）",
        "MotorControl.VelCycleStopMs" => "速度循环停止间隔（ms）",
        "MotorControl.VelCycleLoops" => "速度循环次数（0=无限）",
        "MotorControl.PositionA" => "位置循环位置A",
        "MotorControl.PositionB" => "位置循环位置B",
        "MotorControl.PositionWindow" => "位置到达窗口",
        "MotorControl.LoopCount" => "位置循环次数（0=无限）",
        "MotorControl.ProfileVelocity" => "位置模式速度",
        "MotorControl.CycleAccelMs" => "位置模式加速度（ms）",
        "MotorControl.CycleDecelMs" => "位置模式减速度（ms）",
        "MotorControl.HomingParam2034" => "回零参数 0x2034",
        "MotorControl.HomingTimeout" => "回零超时（秒）",
        "MotorControl.TargetTorque" => "力矩模式目标扭矩",
        "MotorControl.MaxSpeedRpm" => "力矩模式最大速度（RPM）",
        "MotorControl.TorqueAccelMs" => "力矩模式加速度（ms）",

        // MultiNodeLinkage
        "MultiNodeLinkage.JogVelocity" => "多轴联动点动速度（RPM）",
        "MultiNodeLinkage.PositionTolerance" => "多轴联动位置容差",
        "MultiNodeLinkage.PositionVelocity" => "多轴联动位置模式速度",
        "MultiNodeLinkage.PositionAccelMs" => "多轴联动加速度（ms）",
        "MultiNodeLinkage.PositionDecelMs" => "多轴联动减速度（ms）",

        // ProtocolTimings
        "ProtocolTimings.TestSequencePollingMs" => "耐久测试轮询间隔（毫秒）",
        "ProtocolTimings.ModbusReadPollingMs" => "Modbus 读取轮询间隔（毫秒）",
        "ProtocolTimings.ModbusWriteBurstBeforeRead" => "Modbus 连续写后强制读次数",
        "ProtocolTimings.ModbusTelemetryCacheMaxAgeMs" => "Modbus 遥测缓存最大有效期（毫秒）",
        "ProtocolTimings.VelocityZeroThresholdRpm" => "零速阈值（RPM）",
        "ProtocolTimings.VelocityZeroTimeoutMs" => "零速超时（毫秒）",
        "ProtocolTimings.VelocityZeroPollingMs" => "零速检测轮询间隔（毫秒）",
        "ProtocolTimings.PositionArrivalPollingMs" => "位置到达轮询间隔（毫秒）",

        // TpdoMapping
        "TpdoMapping.PdoChannels" => "TPDO 通道配置列表（通过 PDO 配置界面管理）",

        // StallTest
        "StallTest.StallTorque" => "堵转目标扭矩百分比（%），与电机最大电流相关，需大于电机空载扭矩",
        "StallTest.MaxSpeed" => "扭矩模式最高速度限制，单位 rpm（转/分钟）",
        "StallTest.TorqueTimeoutMs" => "扭矩超时时间，扭矩值达到目标后开始计时，超时未收到报警码则判定堵转失败，单位 ms（毫秒）",
        "StallTest.CycleCount" => "堵转测试循环次数，每次收到报警码、复位成功算一个循环",
        "StallTest.AlarmResetMaxCount" => "报警复位最大重试次数，收到报警码后复位并检测清零，超过该次数未清零则中止测试",
        "StallTest.CycleIntervalMs" => "堵转测试循环间隔时间，上一次循环结束后等待的间隔时间，单位 ms（毫秒）",

        _ => ""
    };
}
