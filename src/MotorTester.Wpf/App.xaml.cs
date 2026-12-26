using System.IO;
using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Serilog;
using MotorTester.Core.Abstractions;
using MotorTester.Core.Configuration;
using MotorTester.Core.Firmware;
using MotorTester.Core.Mileage;
using MotorTester.Core.MultiNode;
using MotorTester.Core.Protocols;
using MotorTester.Core.Parameters;
using MotorTester.Core.Settings;
using MotorTester.Infrastructure;
using MotorTester.Infrastructure.CanOpen;
using MotorTester.Infrastructure.Modbus;
using MotorTester.Infrastructure.Zlg;
using MotorTester.Wpf.Concurrency;
using MotorTester.Wpf.Services;
using MotorTester.Wpf.ViewModels;

namespace MotorTester.Wpf;

public partial class App : Application
{
    private readonly ServiceProvider _services;

    public ServiceProvider Services => _services;

    public App()
    {
        LegacyLayoutMigrator.Migrate(AppContext.BaseDirectory);
        ConfigureLogging();

        var sc = new ServiceCollection();

        sc.AddLogging(builder => builder.AddSerilog(dispose: true));

        sc.AddSingleton<ISettingsService, YamlSettingsService>();
        sc.AddSingleton(sp =>
        {
            var settings = sp.GetRequiredService<ISettingsService>();
            return settings.Current.ProtocolTimings;
        });
        sc.AddSingleton<ICanBus, ZlgCanBus>();
        sc.AddSingleton<ICanTrafficGate, CanTrafficGate>();
        sc.AddSingleton<IModbusClient, ModbusRtuClient>();
        sc.AddSingleton<ITorqueSensorReader, TorqueSensorReader>();
        sc.AddSingleton<ITorqueTelemetryCache, TorqueTelemetryCache>();
        sc.AddSingleton<ICanOpenRouter, CanOpenRouter>();
        sc.AddSingleton<INmtService, NmtService>();
        sc.AddSingleton<ISdoClient>(sp =>
        {
            var protocol = sp.GetRequiredService<ISettingsService>().Current.Protocol;
            return new SdoClient(
                sp.GetRequiredService<ICanBus>(),
                sp.GetRequiredService<ICanOpenRouter>(),
                sp.GetRequiredService<ILogger<SdoClient>>(),
                protocol.SdoTimeoutMs,
                protocol.SdoMaxConcurrentTransactions,
                protocol.SdoInterFrameGapMs,
                protocol.SdoSameNodeGapMs,
                protocol.SdoWriteBurstBeforeRead,
                sp.GetRequiredService<ICanTrafficGate>());
        });
        sc.AddSingleton<SdoTelemetryService>();
        sc.AddSingleton<ISdoTelemetryService>(sp => sp.GetRequiredService<SdoTelemetryService>());
        sc.AddSingleton<ISdoSnapshotStore>(sp => sp.GetRequiredService<SdoTelemetryService>());
        sc.AddSingleton<ITpdoConfigurator>(sp => new TpdoConfigurator(
            sp.GetRequiredService<ISdoClient>()));
        sc.AddSingleton<IRpdoConfigurator>(sp => new RpdoConfigurator(
            sp.GetRequiredService<ISdoClient>(),
            sp.GetRequiredService<ILogger<RpdoConfigurator>>()));
        sc.AddSingleton<IUiDispatcher, WpfDispatcher>();
        sc.AddSingleton<IMotorControllerFactory, MotorControllerFactory>();

        sc.AddSingleton<INodeExecutionPolicy, NodeExecutionPolicy>();
        sc.AddSingleton<INodeCommandBroker, NodeCommandBroker>();
        sc.AddSingleton<CommunicationConnectService>();
        sc.AddSingleton<CanBaudRateDetectionService>();

        sc.AddSingleton<IMultiNodeCoordinator, MultiNodeCoordinator>();

        sc.AddSingleton<FirmwareUpdateService>();
        sc.AddSingleton<MotorParamImportService>();
        sc.AddSingleton<UpdateCoordinator>();

        sc.AddSingleton<ParameterService>();
        sc.AddSingleton<MileageRepository>(_ =>
            new MileageRepository(Path.Combine(AppContext.BaseDirectory, "persist", "kilometer.csv")));

        sc.AddSingleton<ConnectionViewModel>();
        sc.AddSingleton<CommunicationSettingsViewModel>();
        sc.AddSingleton<SoftwareParamsViewModel>();
        sc.AddSingleton<RawFrameMonitorViewModel>();
        sc.AddSingleton<CanOpenDiagViewModel>();
        sc.AddSingleton<INodeWorkspaceManager, NodeWorkspaceManager>();
        sc.AddSingleton<MultiNodeLinkageViewModel>();
        sc.AddSingleton<TestMonitorViewModel>();
        sc.AddSingleton<ModbusFrameMonitorViewModel>();
        sc.AddSingleton<MainViewModel>();
        sc.AddTransient<MainWindow>();

        _services = sc.BuildServiceProvider();
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var csvPath = Path.Combine(AppContext.BaseDirectory, "data", "parameters.csv");
        try
        {
            ParameterRegistry.LoadFromCsv(csvPath);
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                $"无法加载参数表文件，程序将退出。\n\n{ex.Message}",
                "参数表加载失败",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown(1);
            return;
        }

        // 加载报警码映射表
        var alarmCsvPath = Path.Combine(AppContext.BaseDirectory, "config", "AlarmCode.csv");
        if (File.Exists(alarmCsvPath))
            AlarmDecoder.LoadFromCsv(alarmCsvPath);

        var window = _services.GetRequiredService<MainWindow>();
        window.Show();

        var updateCoordinator = _services.GetRequiredService<UpdateCoordinator>();
        var failedArg = e.Args.FirstOrDefault(a =>
            a.StartsWith("--update-failed=", StringComparison.OrdinalIgnoreCase));
        if (failedArg is not null)
        {
            var logPath = failedArg["--update-failed=".Length..].Trim('"');
            var detail = ReadUpdateFailureDetail(logPath);
            MessageBox.Show(
                window,
                "自动更新失败，已恢复旧版本。\n\n" +
                $"日志文件：{logPath}" + (string.IsNullOrWhiteSpace(detail) ? string.Empty : $"\n\n{detail}"),
                "自动更新失败",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        TryDeleteUpdateCache();
        _ = updateCoordinator.CheckOnStartupAsync(window);
    }

    private static string ReadUpdateFailureDetail(string logPath)
    {
        try
        {
            if (!File.Exists(logPath))
                return string.Empty;
            var lines = File.ReadLines(logPath).TakeLast(12).ToList();
            return string.Join(Environment.NewLine, lines);
        }
        catch
        {
            return string.Empty;
        }
    }

    private static void TryDeleteUpdateCache()
    {
        try
        {
            var updateDir = Path.Combine(AppContext.BaseDirectory, "persist", "update");
            if (Directory.Exists(updateDir))
                Directory.Delete(updateDir, recursive: true);
        }
        catch
        {
            // 清理失败不影响启动
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _services.GetRequiredService<INodeWorkspaceManager>().SaveAllMileage();
        _services.GetRequiredService<ICanBus>().Close();
        _services.Dispose();
        Log.CloseAndFlush();
        base.OnExit(e);
    }

    private static void ConfigureLogging()
    {
        var logDir = Path.Combine(AppContext.BaseDirectory, "persist", "logs");
        Directory.CreateDirectory(logDir);

        var config = new LoggerConfiguration()
            .MinimumLevel.Debug()
            .WriteTo.File(
                Path.Combine(logDir, "motor-tester-.log"),
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: 30,
                outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff} [{Level:u3}] {SourceContext} - {Message:lj}{NewLine}{Exception}");

#if DEBUG
        config.WriteTo.Console(outputTemplate: "{Timestamp:HH:mm:ss} [{Level:u3}] {SourceContext} - {Message:lj}{NewLine}{Exception}");
#endif

        Log.Logger = config.CreateLogger();
    }
}
